#include "liv_linux_encoder.h"
#include "mp4_muxer.h"

#include <wels/codec_api.h>
#include <fdk-aac/aacenc_lib.h>

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>

struct LivEncContext {
    ISVCEncoder* h264 = nullptr;
    HANDLE_AACENCODER aac = nullptr;
    Mp4Muxer* muxer = nullptr;

    int32_t width = 0;
    int32_t height = 0;
    int32_t fps = 30;
    int32_t audio_sr = 48000;
    int32_t audio_ch = 2;
    int32_t aac_frame_samples = 1024;
    int32_t aac_max_out = 8192;

    std::vector<uint8_t> yuv_buf;
    std::vector<uint8_t> nal_buf;
    std::vector<int16_t> pcm_pending;
    std::vector<uint8_t> aac_out;
    char last_error[256] = {0};
};

static void set_err(char* dst, int32_t cap, const char* msg) {
    if (!dst || cap <= 0) return;
    std::snprintf(dst, (size_t)cap, "%s", msg ? msg : "unknown error");
}

static inline uint8_t clamp_u8(int v) {
    return (uint8_t)(v < 0 ? 0 : (v > 255 ? 255 : v));
}

static void rgba_to_i420(const uint8_t* rgba, int src_w, int src_h, int flip_y,
                         uint8_t* y_plane, uint8_t* u_plane, uint8_t* v_plane,
                         int dst_w, int dst_h) {
    const int same_size = (src_w == dst_w && src_h == dst_h);
    const int uv_w = dst_w / 2;

    for (int y = 0; y < dst_h; y += 2) {
        int sy0 = same_size ? y : (int)((int64_t)y * src_h / dst_h);
        int sy1 = same_size ? (y + 1) : (int)((int64_t)(y + 1) * src_h / dst_h);
        if (sy1 >= src_h) sy1 = src_h - 1;
        if (flip_y) { sy0 = src_h - 1 - sy0; sy1 = src_h - 1 - sy1; }

        const uint8_t* r0 = rgba + (size_t)sy0 * (size_t)src_w * 4;
        const uint8_t* r1 = rgba + (size_t)sy1 * (size_t)src_w * 4;
        uint8_t* yd0 = y_plane + (size_t)y * (size_t)dst_w;
        uint8_t* yd1 = yd0 + dst_w;
        uint8_t* ud  = u_plane + (size_t)(y / 2) * (size_t)uv_w;
        uint8_t* vd  = v_plane + (size_t)(y / 2) * (size_t)uv_w;

        for (int x = 0; x < dst_w; x += 2) {
            int sx0 = same_size ? x : (int)((int64_t)x * src_w / dst_w);
            int sx1 = same_size ? (x + 1) : (int)((int64_t)(x + 1) * src_w / dst_w);
            if (sx1 >= src_w) sx1 = src_w - 1;

            const uint8_t* p00 = r0 + sx0 * 4;
            const uint8_t* p01 = r0 + sx1 * 4;
            const uint8_t* p10 = r1 + sx0 * 4;
            const uint8_t* p11 = r1 + sx1 * 4;

            yd0[x]     = clamp_u8(((66 * p00[0] + 129 * p00[1] + 25 * p00[2] + 128) >> 8) + 16);
            yd0[x + 1] = clamp_u8(((66 * p01[0] + 129 * p01[1] + 25 * p01[2] + 128) >> 8) + 16);
            yd1[x]     = clamp_u8(((66 * p10[0] + 129 * p10[1] + 25 * p10[2] + 128) >> 8) + 16);
            yd1[x + 1] = clamp_u8(((66 * p11[0] + 129 * p11[1] + 25 * p11[2] + 128) >> 8) + 16);

            int r = (p00[0] + p01[0] + p10[0] + p11[0] + 2) >> 2;
            int g = (p00[1] + p01[1] + p10[1] + p11[1] + 2) >> 2;
            int b = (p00[2] + p01[2] + p10[2] + p11[2] + 2) >> 2;

            ud[x >> 1] = clamp_u8(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128);
            vd[x >> 1] = clamp_u8(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128);
        }
    }
}

static int encode_aac_chunk(LivEncContext* c, const int16_t* pcm, int num_samples) {
    if (!c->aac || num_samples <= 0) return 1;

    AACENC_BufDesc in_buf = {}, out_buf = {};
    AACENC_InArgs  in_args = {};
    AACENC_OutArgs out_args = {};

    int in_id = IN_AUDIO_DATA;
    int in_size = num_samples * (int)sizeof(int16_t);
    int in_elem = (int)sizeof(int16_t);
    void* in_ptr = (void*)pcm;
    in_buf.numBufs = 1;
    in_buf.bufs = &in_ptr;
    in_buf.bufferIdentifiers = &in_id;
    in_buf.bufSizes = &in_size;
    in_buf.bufElSizes = &in_elem;

    int out_id = OUT_BITSTREAM_DATA;
    int out_size = (int)c->aac_out.size();
    int out_elem = 1;
    void* out_ptr = c->aac_out.data();
    out_buf.numBufs = 1;
    out_buf.bufs = &out_ptr;
    out_buf.bufferIdentifiers = &out_id;
    out_buf.bufSizes = &out_size;
    out_buf.bufElSizes = &out_elem;

    in_args.numInSamples = num_samples;
    AACENC_ERROR err = aacEncEncode(c->aac, &in_buf, &out_buf, &in_args, &out_args);
    if (err != AACENC_OK) {
        std::snprintf(c->last_error, sizeof(c->last_error), "aacEncEncode failed: %d", (int)err);
        return 0;
    }
    if (out_args.numOutBytes > 0) {
        if (!mp4_write_audio_frame(c->muxer, c->aac_out.data(), (size_t)out_args.numOutBytes)) {
            set_err(c->last_error, (int32_t)sizeof(c->last_error), "mp4_write_audio_frame failed");
            return 0;
        }
    }
    return 1;
}

extern "C" {

LIV_API int32_t liv_enc_version(void) { return 1; }

LIV_API void* liv_enc_create(const LivEncConfig* cfg, char* err_buf, int32_t err_buf_len) {
    if (!cfg || !cfg->output_path) {
        set_err(err_buf, err_buf_len, "Invalid LivEncConfig");
        return nullptr;
    }

    auto* c = new LivEncContext();
    c->width    = (cfg->width  > 0 ? cfg->width  : 1280) & ~1;
    c->height   = (cfg->height > 0 ? cfg->height : 720)  & ~1;
    c->fps      = cfg->framerate > 0 ? cfg->framerate : 30;
    c->audio_sr = cfg->audio_sample_rate > 0 ? cfg->audio_sample_rate : 48000;
    c->audio_ch = (cfg->audio_channels == 1) ? 1 : 2;
    int32_t vbr = cfg->video_bitrate > 0 ? cfg->video_bitrate : 8000000;
    if (vbr < 500000) vbr = 500000;
    if (vbr > 50000000) vbr = 50000000;
    int32_t abr = cfg->audio_bitrate > 0 ? cfg->audio_bitrate : 192000;
    if (abr < 64000) abr = 64000;
    if (abr > 320000) abr = 320000;

    // 1. OpenH264 encoder
    if (WelsCreateSVCEncoder(&c->h264) != 0 || !c->h264) {
        set_err(err_buf, err_buf_len, "WelsCreateSVCEncoder failed");
        liv_enc_destroy(c);
        return nullptr;
    }

    int logLevel = WELS_LOG_QUIET;
    c->h264->SetOption(ENCODER_OPTION_TRACE_LEVEL, &logLevel);

    SEncParamExt param;
    std::memset(&param, 0, sizeof(param));
    c->h264->GetDefaultParams(&param);
    param.iUsageType       = CAMERA_VIDEO_REAL_TIME;
    param.iPicWidth        = c->width;
    param.iPicHeight       = c->height;
    param.iTargetBitrate   = vbr;
    param.iMaxBitrate      = vbr + vbr / 2;
    param.fMaxFrameRate    = (float)c->fps;
    param.iRCMode          = RC_BITRATE_MODE;
    param.uiIntraPeriod    = (unsigned int)(c->fps * 2);
    param.bEnableFrameSkip = false;
    param.eSpsPpsIdStrategy = CONSTANT_ID;
    param.iSpatialLayerNum = 1;
    param.iMultipleThreadIdc = 0; // auto threads
    param.sSpatialLayers[0].iVideoWidth        = c->width;
    param.sSpatialLayers[0].iVideoHeight       = c->height;
    param.sSpatialLayers[0].fFrameRate         = (float)c->fps;
    param.sSpatialLayers[0].iSpatialBitrate    = vbr;
    param.sSpatialLayers[0].iMaxSpatialBitrate = param.iMaxBitrate;
    param.sSpatialLayers[0].uiProfileIdc       = PRO_BASELINE;

    if (c->h264->InitializeExt(&param) != cmResultSuccess) {
        set_err(err_buf, err_buf_len, "OpenH264 InitializeExt failed");
        liv_enc_destroy(c);
        return nullptr;
    }

    int fmt = videoFormatI420;
    c->h264->SetOption(ENCODER_OPTION_DATAFORMAT, &fmt);
    c->yuv_buf.resize((size_t)c->width * (size_t)c->height * 3 / 2);

    // 2. FDK-AAC encoder (AAC-LC, raw frames for MP4)
    if (aacEncOpen(&c->aac, 0, (UINT)c->audio_ch) != AACENC_OK) {
        set_err(err_buf, err_buf_len, "aacEncOpen failed");
        liv_enc_destroy(c);
        return nullptr;
    }
    aacEncoder_SetParam(c->aac, AACENC_AOT, AOT_AAC_LC);
    aacEncoder_SetParam(c->aac, AACENC_SAMPLERATE, (UINT)c->audio_sr);
    aacEncoder_SetParam(c->aac, AACENC_CHANNELMODE, c->audio_ch == 1 ? MODE_1 : MODE_2);
    aacEncoder_SetParam(c->aac, AACENC_CHANNELORDER, 1);
    aacEncoder_SetParam(c->aac, AACENC_BITRATE, (UINT)abr);
    aacEncoder_SetParam(c->aac, AACENC_TRANSMUX, TT_MP4_RAW);
    aacEncoder_SetParam(c->aac, AACENC_AFTERBURNER, 1);

    if (aacEncEncode(c->aac, nullptr, nullptr, nullptr, nullptr) != AACENC_OK) {
        set_err(err_buf, err_buf_len, "FDK-AAC init failed");
        liv_enc_destroy(c);
        return nullptr;
    }

    AACENC_InfoStruct ainfo;
    std::memset(&ainfo, 0, sizeof(ainfo));
    if (aacEncInfo(c->aac, &ainfo) != AACENC_OK) {
        set_err(err_buf, err_buf_len, "aacEncInfo failed");
        liv_enc_destroy(c);
        return nullptr;
    }
    c->aac_frame_samples = (int32_t)ainfo.frameLength;
    c->aac_max_out = ainfo.maxOutBufBytes > 8192 ? (int32_t)ainfo.maxOutBufBytes : 8192;
    c->aac_out.resize((size_t)c->aac_max_out);

    // 3. MP4 muxer
#ifdef _WIN32
    c->muxer = mp4_create_utf16((const uint16_t*)cfg->output_path, c->width, c->height, c->fps, c->audio_sr, c->audio_ch, abr);
#else
    c->muxer = mp4_create_utf8((const char*)cfg->output_path, c->width, c->height, c->fps, c->audio_sr, c->audio_ch, abr);
#endif
    if (!c->muxer) {
        set_err(err_buf, err_buf_len, "Failed to open output MP4 file");
        liv_enc_destroy(c);
        return nullptr;
    }
    mp4_set_audio_config(c->muxer, ainfo.confBuf, ainfo.confSize, (uint32_t)c->aac_frame_samples);
    return c;
}

LIV_API int32_t liv_enc_write_video_rgba(void* ctx, const uint8_t* rgba, int32_t src_w, int32_t src_h, int32_t flip_y, uint64_t pts_us) {
    auto* c = (LivEncContext*)ctx;
    if (!c || !c->h264 || !c->muxer || !rgba || src_w <= 0 || src_h <= 0) return 0;

    size_t y_size = (size_t)c->width * (size_t)c->height;
    uint8_t* y_plane = c->yuv_buf.data();
    uint8_t* u_plane = y_plane + y_size;
    uint8_t* v_plane = u_plane + y_size / 4;

    rgba_to_i420(rgba, src_w, src_h, flip_y, y_plane, u_plane, v_plane, c->width, c->height);

    SSourcePicture pic;
    std::memset(&pic, 0, sizeof(pic));
    pic.iPicWidth    = c->width;
    pic.iPicHeight   = c->height;
    pic.iColorFormat = videoFormatI420;
    pic.iStride[0]   = c->width;
    pic.iStride[1]   = c->width / 2;
    pic.iStride[2]   = c->width / 2;
    pic.pData[0]     = y_plane;
    pic.pData[1]     = u_plane;
    pic.pData[2]     = v_plane;
    pic.uiTimeStamp  = (long long)(pts_us / 1000ULL);

    SFrameBSInfo bs;
    std::memset(&bs, 0, sizeof(bs));
    int rv = c->h264->EncodeFrame(&pic, &bs);
    if (rv != cmResultSuccess) {
        std::snprintf(c->last_error, sizeof(c->last_error), "OpenH264 EncodeFrame failed: %d", rv);
        return 0;
    }
    if (bs.eFrameType == videoFrameTypeSkip || bs.iFrameSizeInBytes <= 0) return 1;

    c->nal_buf.clear();
    for (int l = 0; l < bs.iLayerNum; l++) {
        const SLayerBSInfo& layer = bs.sLayerInfo[l];
        size_t layer_bytes = 0;
        for (int n = 0; n < layer.iNalCount; n++) layer_bytes += (size_t)layer.pNalLengthInByte[n];
        if (layer_bytes > 0 && layer.pBsBuf) {
            c->nal_buf.insert(c->nal_buf.end(), layer.pBsBuf, layer.pBsBuf + layer_bytes);
        }
    }

    if (!c->nal_buf.empty()) {
        if (!mp4_write_video_annexb(c->muxer, c->nal_buf.data(), c->nal_buf.size(), pts_us)) {
            set_err(c->last_error, (int32_t)sizeof(c->last_error), "mp4_write_video_annexb failed");
            return 0;
        }
    }
    return 1;
}

LIV_API int32_t liv_enc_write_audio_f32(void* ctx, const float* samples, int32_t num_floats) {
    auto* c = (LivEncContext*)ctx;
    if (!c || !c->aac || !c->muxer || !samples || num_floats <= 0) return 1;

    size_t prev = c->pcm_pending.size();
    c->pcm_pending.resize(prev + (size_t)num_floats);
    for (int32_t i = 0; i < num_floats; i++) {
        float f = samples[i];
        if (f > 1.0f) f = 1.0f;
        else if (f < -1.0f) f = -1.0f;
        c->pcm_pending[prev + (size_t)i] = (int16_t)(f * 32767.0f);
    }

    const size_t chunk = (size_t)c->aac_frame_samples * (size_t)c->audio_ch;
    size_t offset = 0;
    while (c->pcm_pending.size() - offset >= chunk) {
        if (!encode_aac_chunk(c, c->pcm_pending.data() + offset, (int)chunk)) return 0;
        offset += chunk;
    }
    if (offset > 0) {
        c->pcm_pending.erase(c->pcm_pending.begin(), c->pcm_pending.begin() + (ptrdiff_t)offset);
    }
    return 1;
}

LIV_API int32_t liv_enc_finalize(void* ctx) {
    auto* c = (LivEncContext*)ctx;
    if (!c || !c->muxer) return 0;

    if (c->aac && !c->pcm_pending.empty()) {
        const size_t chunk = (size_t)c->aac_frame_samples * (size_t)c->audio_ch;
        c->pcm_pending.resize(chunk, 0);
        encode_aac_chunk(c, c->pcm_pending.data(), (int)chunk);
        c->pcm_pending.clear();
    }

    if (!mp4_finalize(c->muxer)) {
        set_err(c->last_error, (int32_t)sizeof(c->last_error), "mp4_finalize failed");
        return 0;
    }
    return 1;
}

LIV_API void liv_enc_destroy(void* ctx) {
    auto* c = (LivEncContext*)ctx;
    if (!c) return;
    if (c->muxer) { mp4_destroy(c->muxer); c->muxer = nullptr; }
    if (c->aac)   { aacEncClose(&c->aac); c->aac = nullptr; }
    if (c->h264)  { c->h264->Uninitialize(); WelsDestroySVCEncoder(c->h264); c->h264 = nullptr; }
    delete c;
}

LIV_API const char* liv_enc_last_error(void* ctx) {
    auto* c = (LivEncContext*)ctx;
    return c ? c->last_error : "null context";
}

} // extern "C"
