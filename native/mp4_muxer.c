#include "mp4_muxer.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#define FSEEK64 _fseeki64
#define FTELL64 _ftelli64
#else
#define FSEEK64 fseeko
#define FTELL64 ftello
#endif

typedef struct {
    uint64_t offset;
    uint32_t size;
    uint64_t pts;
    uint8_t  keyframe;
} SampleInfo;

typedef struct {
    SampleInfo* items;
    size_t count;
    size_t cap;
} SampleVec;

struct Mp4Muxer {
    FILE* fp;
    uint64_t mdat_start;
    int finalized;

    int32_t width;
    int32_t height;
    int32_t fps;
    int32_t audio_sr;
    int32_t audio_ch;
    int32_t audio_br;
    uint32_t audio_frame_samples;

    uint8_t* sps;
    size_t   sps_len;
    uint8_t* pps;
    size_t   pps_len;
    uint8_t  asc[32];
    size_t   asc_len;

    SampleVec video;
    SampleVec audio;
    uint64_t  last_vpts_90k;
};

static int vec_push(SampleVec* v, SampleInfo s) {
    if (v->count == v->cap) {
        size_t ncap = v->cap ? v->cap * 2 : 1024;
        SampleInfo* p = (SampleInfo*)realloc(v->items, ncap * sizeof(SampleInfo));
        if (!p) return 0;
        v->items = p;
        v->cap = ncap;
    }
    v->items[v->count++] = s;
    return 1;
}

static int w_u8(FILE* f, uint8_t v)  { return fputc(v, f) != EOF; }
static int w_u16(FILE* f, uint16_t v) {
    uint8_t b[2] = { (uint8_t)(v >> 8), (uint8_t)v };
    return fwrite(b, 1, 2, f) == 2;
}
static int w_u24(FILE* f, uint32_t v) {
    uint8_t b[3] = { (uint8_t)(v >> 16), (uint8_t)(v >> 8), (uint8_t)v };
    return fwrite(b, 1, 3, f) == 3;
}
static int w_u32(FILE* f, uint32_t v) {
    uint8_t b[4] = { (uint8_t)(v >> 24), (uint8_t)(v >> 16), (uint8_t)(v >> 8), (uint8_t)v };
    return fwrite(b, 1, 4, f) == 4;
}
static int w_u64(FILE* f, uint64_t v) {
    return w_u32(f, (uint32_t)(v >> 32)) && w_u32(f, (uint32_t)v);
}
static int w_tag(FILE* f, const char tag[4]) { return fwrite(tag, 1, 4, f) == 4; }
static int w_zeros(FILE* f, size_t n) {
    uint8_t z[64] = {0};
    while (n > 0) {
        size_t chunk = n > sizeof(z) ? sizeof(z) : n;
        if (fwrite(z, 1, chunk, f) != chunk) return 0;
        n -= chunk;
    }
    return 1;
}

static uint64_t box_begin(FILE* f, const char tag[4]) {
    uint64_t pos = (uint64_t)FTELL64(f);
    w_u32(f, 0);
    w_tag(f, tag);
    return pos;
}

static void box_end(FILE* f, uint64_t pos) {
    uint64_t end = (uint64_t)FTELL64(f);
    FSEEK64(f, (int64_t)pos, SEEK_SET);
    w_u32(f, (uint32_t)(end - pos));
    FSEEK64(f, (int64_t)end, SEEK_SET);
}

static int w_fullbox_hdr(FILE* f, uint8_t ver, uint32_t flags) {
    return w_u32(f, ((uint32_t)ver << 24) | (flags & 0x00FFFFFFu));
}

static int w_identity_matrix(FILE* f) {
    return w_u32(f, 0x00010000) && w_u32(f, 0) && w_u32(f, 0) &&
           w_u32(f, 0) && w_u32(f, 0x00010000) && w_u32(f, 0) &&
           w_u32(f, 0) && w_u32(f, 0) && w_u32(f, 0x40000000);
}

static Mp4Muxer* mp4_init_file(FILE* fp, int32_t width, int32_t height, int32_t fps,
                               int32_t audio_sr, int32_t audio_ch, int32_t audio_br) {
    if (!fp) return NULL;
    Mp4Muxer* m = (Mp4Muxer*)calloc(1, sizeof(Mp4Muxer));
    if (!m) { fclose(fp); return NULL; }
    m->fp = fp;
    m->width = width;
    m->height = height;
    m->fps = fps > 0 ? fps : 30;
    m->audio_sr = audio_sr > 0 ? audio_sr : 48000;
    m->audio_ch = audio_ch > 0 ? audio_ch : 2;
    m->audio_br = audio_br > 0 ? audio_br : 192000;
    m->audio_frame_samples = 1024;

    // ftyp box
    uint64_t ftyp = box_begin(fp, "ftyp");
    w_tag(fp, "isom");
    w_u32(fp, 0x00000200);
    w_tag(fp, "isom"); w_tag(fp, "iso2"); w_tag(fp, "avc1"); w_tag(fp, "mp41");
    box_end(fp, ftyp);

    // 64-bit extended mdat header
    m->mdat_start = (uint64_t)FTELL64(fp);
    w_u32(fp, 1);
    w_tag(fp, "mdat");
    w_u64(fp, 0);
    return m;
}

Mp4Muxer* mp4_create_utf16(const uint16_t* path_utf16, int32_t width, int32_t height, int32_t fps,
                           int32_t audio_sr, int32_t audio_ch, int32_t audio_br) {
#ifdef _WIN32
    if (!path_utf16) return NULL;
    FILE* fp = _wfopen((const wchar_t*)path_utf16, L"wb");
    return mp4_init_file(fp, width, height, fps, audio_sr, audio_ch, audio_br);
#else
    (void)path_utf16; (void)width; (void)height; (void)fps;
    (void)audio_sr; (void)audio_ch; (void)audio_br;
    return NULL;
#endif
}

Mp4Muxer* mp4_create_utf8(const char* path_utf8, int32_t width, int32_t height, int32_t fps,
                          int32_t audio_sr, int32_t audio_ch, int32_t audio_br) {
    if (!path_utf8) return NULL;
    FILE* fp = fopen(path_utf8, "wb");
    return mp4_init_file(fp, width, height, fps, audio_sr, audio_ch, audio_br);
}

void mp4_set_audio_config(Mp4Muxer* m, const uint8_t* asc, size_t asc_len, uint32_t frame_samples) {
    if (!m || !asc || asc_len == 0 || asc_len > sizeof(m->asc)) return;
    memcpy(m->asc, asc, asc_len);
    m->asc_len = asc_len;
    if (frame_samples > 0) m->audio_frame_samples = frame_samples;
}

static size_t find_start_code(const uint8_t* data, size_t len, size_t from, size_t* sc_len) {
    for (size_t i = from; i + 2 < len; i++) {
        if (data[i] == 0 && data[i + 1] == 0) {
            if (data[i + 2] == 1) { *sc_len = 3; return i; }
            if (i + 3 < len && data[i + 2] == 0 && data[i + 3] == 1) { *sc_len = 4; return i; }
        }
    }
    return len;
}

int mp4_write_video_annexb(Mp4Muxer* m, const uint8_t* data, size_t len, uint64_t pts_us) {
    if (!m || !m->fp || !data || len < 4) return 0;

    uint64_t sample_offset = (uint64_t)FTELL64(m->fp);
    uint32_t sample_size = 0;
    uint8_t  is_key = 0;

    size_t sc_len = 0;
    size_t pos = find_start_code(data, len, 0, &sc_len);
    while (pos < len) {
        size_t nal_start = pos + sc_len;
        size_t next_sc_len = 0;
        size_t next_pos = find_start_code(data, len, nal_start, &next_sc_len);
        size_t nal_len = next_pos - nal_start;

        while (nal_len > 0 && data[nal_start + nal_len - 1] == 0) nal_len--;

        if (nal_len > 0) {
            const uint8_t* nal = data + nal_start;
            uint8_t nal_type = nal[0] & 0x1F;
            if (nal_type == 7) {
                if (!m->sps) {
                    m->sps = (uint8_t*)malloc(nal_len);
                    if (m->sps) { memcpy(m->sps, nal, nal_len); m->sps_len = nal_len; }
                }
            } else if (nal_type == 8) {
                if (!m->pps) {
                    m->pps = (uint8_t*)malloc(nal_len);
                    if (m->pps) { memcpy(m->pps, nal, nal_len); m->pps_len = nal_len; }
                }
            } else if (nal_type != 9) {
                if (nal_type == 5) is_key = 1;
                if (!w_u32(m->fp, (uint32_t)nal_len)) return 0;
                if (fwrite(nal, 1, nal_len, m->fp) != nal_len) return 0;
                sample_size += 4 + (uint32_t)nal_len;
            }
        }
        pos = next_pos;
        sc_len = next_sc_len;
    }

    if (sample_size == 0) return 1;

    uint64_t pts_90k = (pts_us * 90000ULL) / 1000000ULL;
    if (m->video.count > 0 && pts_90k <= m->last_vpts_90k) {
        pts_90k = m->last_vpts_90k + 1;
    }
    m->last_vpts_90k = pts_90k;

    SampleInfo s = { sample_offset, sample_size, pts_90k, is_key };
    return vec_push(&m->video, s);
}

int mp4_write_audio_frame(Mp4Muxer* m, const uint8_t* data, size_t len) {
    if (!m || !m->fp || !data || len == 0) return 0;
    uint64_t offset = (uint64_t)FTELL64(m->fp);
    if (fwrite(data, 1, len, m->fp) != len) return 0;
    SampleInfo s = { offset, (uint32_t)len, m->audio.count * m->audio_frame_samples, 1 };
    return vec_push(&m->audio, s);
}

static void write_dinf(FILE* f) {
    uint64_t dinf = box_begin(f, "dinf");
    uint64_t dref = box_begin(f, "dref");
    w_fullbox_hdr(f, 0, 0);
    w_u32(f, 1);
    uint64_t url = box_begin(f, "url ");
    w_fullbox_hdr(f, 0, 1);
    box_end(f, url);
    box_end(f, dref);
    box_end(f, dinf);
}

static void write_stsc_stsz_co64(FILE* f, const SampleVec* v) {
    // stsc: 1 sample per chunk
    uint64_t stsc = box_begin(f, "stsc");
    w_fullbox_hdr(f, 0, 0);
    w_u32(f, 1);
    w_u32(f, 1); w_u32(f, 1); w_u32(f, 1);
    box_end(f, stsc);

    // stsz
    uint64_t stsz = box_begin(f, "stsz");
    w_fullbox_hdr(f, 0, 0);
    w_u32(f, 0);
    w_u32(f, (uint32_t)v->count);
    for (size_t i = 0; i < v->count; i++) w_u32(f, v->items[i].size);
    box_end(f, stsz);

    // co64
    uint64_t co64 = box_begin(f, "co64");
    w_fullbox_hdr(f, 0, 0);
    w_u32(f, (uint32_t)v->count);
    for (size_t i = 0; i < v->count; i++) w_u64(f, v->items[i].offset);
    box_end(f, co64);
}

static void write_video_trak(Mp4Muxer* m, uint32_t mvhd_dur_ms, uint64_t v_dur_90k, uint32_t default_delta) {
    FILE* f = m->fp;
    uint64_t trak = box_begin(f, "trak");

    uint64_t tkhd = box_begin(f, "tkhd");
    w_fullbox_hdr(f, 0, 3);
    w_u32(f, 0); w_u32(f, 0);
    w_u32(f, 1); // track_id
    w_u32(f, 0);
    w_u32(f, mvhd_dur_ms);
    w_zeros(f, 8);
    w_u16(f, 0); w_u16(f, 0); w_u16(f, 0); w_u16(f, 0);
    w_identity_matrix(f);
    w_u32(f, (uint32_t)m->width << 16);
    w_u32(f, (uint32_t)m->height << 16);
    box_end(f, tkhd);

    uint64_t mdia = box_begin(f, "mdia");

    uint64_t mdhd = box_begin(f, "mdhd");
    w_fullbox_hdr(f, 0, 0);
    w_u32(f, 0); w_u32(f, 0);
    w_u32(f, 90000);
    w_u32(f, (uint32_t)v_dur_90k);
    w_u16(f, 0x55C4); w_u16(f, 0);
    box_end(f, mdhd);

    uint64_t hdlr = box_begin(f, "hdlr");
    w_fullbox_hdr(f, 0, 0);
    w_u32(f, 0); w_tag(f, "vide"); w_zeros(f, 12);
    fwrite("VideoHandler\0", 1, 13, f);
    box_end(f, hdlr);

    uint64_t minf = box_begin(f, "minf");
    uint64_t vmhd = box_begin(f, "vmhd");
    w_fullbox_hdr(f, 0, 1);
    w_zeros(f, 8);
    box_end(f, vmhd);
    write_dinf(f);

    uint64_t stbl = box_begin(f, "stbl");

    // stsd -> avc1 -> avcC
    uint64_t stsd = box_begin(f, "stsd");
    w_fullbox_hdr(f, 0, 0);
    w_u32(f, 1);
    uint64_t avc1 = box_begin(f, "avc1");
    w_zeros(f, 6); w_u16(f, 1);
    w_zeros(f, 16);
    w_u16(f, (uint16_t)m->width); w_u16(f, (uint16_t)m->height);
    w_u32(f, 0x00480000); w_u32(f, 0x00480000);
    w_u32(f, 0); w_u16(f, 1);
    w_zeros(f, 32);
    w_u16(f, 0x0018); w_u16(f, 0xFFFF);

    uint64_t avcc = box_begin(f, "avcC");
    w_u8(f, 1);
    w_u8(f, m->sps_len > 1 ? m->sps[1] : 0x42);
    w_u8(f, m->sps_len > 2 ? m->sps[2] : 0xC0);
    w_u8(f, m->sps_len > 3 ? m->sps[3] : 0x28);
    w_u8(f, 0xFF);
    w_u8(f, 0xE1);
    w_u16(f, (uint16_t)m->sps_len);
    fwrite(m->sps, 1, m->sps_len, f);
    w_u8(f, 1);
    w_u16(f, (uint16_t)m->pps_len);
    fwrite(m->pps, 1, m->pps_len, f);
    box_end(f, avcc);
    box_end(f, avc1);
    box_end(f, stsd);

    // stts (run-length compressed deltas from real timestamps)
    uint64_t stts = box_begin(f, "stts");
    w_fullbox_hdr(f, 0, 0);
    uint64_t cnt_pos = (uint64_t)FTELL64(f);
    w_u32(f, 0);
    uint32_t entries = 0, run_cnt = 0, run_delta = 0;
    for (size_t i = 0; i < m->video.count; i++) {
        uint32_t d = (i + 1 < m->video.count)
            ? (uint32_t)(m->video.items[i + 1].pts - m->video.items[i].pts)
            : default_delta;
        if (d == 0) d = 1;
        if (run_cnt == 0) { run_delta = d; run_cnt = 1; }
        else if (d == run_delta) { run_cnt++; }
        else { w_u32(f, run_cnt); w_u32(f, run_delta); entries++; run_delta = d; run_cnt = 1; }
    }
    if (run_cnt > 0) { w_u32(f, run_cnt); w_u32(f, run_delta); entries++; }
    uint64_t stts_end = (uint64_t)FTELL64(f);
    FSEEK64(f, (int64_t)cnt_pos, SEEK_SET);
    w_u32(f, entries);
    FSEEK64(f, (int64_t)stts_end, SEEK_SET);
    box_end(f, stts);

    // stss (keyframes)
    uint32_t key_cnt = 0;
    for (size_t i = 0; i < m->video.count; i++) if (m->video.items[i].keyframe) key_cnt++;
    if (key_cnt > 0) {
        uint64_t stss = box_begin(f, "stss");
        w_fullbox_hdr(f, 0, 0);
        w_u32(f, key_cnt);
        for (size_t i = 0; i < m->video.count; i++)
            if (m->video.items[i].keyframe) w_u32(f, (uint32_t)(i + 1));
        box_end(f, stss);
    }

    write_stsc_stsz_co64(f, &m->video);
    box_end(f, stbl);
    box_end(f, minf);
    box_end(f, mdia);
    box_end(f, trak);
}

static void write_audio_trak(Mp4Muxer* m, uint32_t mvhd_dur_ms, uint64_t a_dur_sr) {
    FILE* f = m->fp;
    uint64_t trak = box_begin(f, "trak");

    uint64_t tkhd = box_begin(f, "tkhd");
    w_fullbox_hdr(f, 0, 3);
    w_u32(f, 0); w_u32(f, 0);
    w_u32(f, 2); // track_id
    w_u32(f, 0);
    w_u32(f, mvhd_dur_ms);
    w_zeros(f, 8);
    w_u16(f, 0); w_u16(f, 1); w_u16(f, 0x0100); w_u16(f, 0);
    w_identity_matrix(f);
    w_u32(f, 0); w_u32(f, 0);
    box_end(f, tkhd);

    uint64_t mdia = box_begin(f, "mdia");

    uint64_t mdhd = box_begin(f, "mdhd");
    w_fullbox_hdr(f, 0, 0);
    w_u32(f, 0); w_u32(f, 0);
    w_u32(f, (uint32_t)m->audio_sr);
    w_u32(f, (uint32_t)a_dur_sr);
    w_u16(f, 0x55C4); w_u16(f, 0);
    box_end(f, mdhd);

    uint64_t hdlr = box_begin(f, "hdlr");
    w_fullbox_hdr(f, 0, 0);
    w_u32(f, 0); w_tag(f, "soun"); w_zeros(f, 12);
    fwrite("SoundHandler\0", 1, 13, f);
    box_end(f, hdlr);

    uint64_t minf = box_begin(f, "minf");
    uint64_t smhd = box_begin(f, "smhd");
    w_fullbox_hdr(f, 0, 0);
    w_zeros(f, 4);
    box_end(f, smhd);
    write_dinf(f);

    uint64_t stbl = box_begin(f, "stbl");

    // stsd -> mp4a -> esds
    uint64_t stsd = box_begin(f, "stsd");
    w_fullbox_hdr(f, 0, 0);
    w_u32(f, 1);
    uint64_t mp4a = box_begin(f, "mp4a");
    w_zeros(f, 6); w_u16(f, 1);
    w_zeros(f, 8);
    w_u16(f, (uint16_t)m->audio_ch);
    w_u16(f, 16);
    w_u16(f, 0); w_u16(f, 0);
    w_u32(f, (uint32_t)m->audio_sr << 16);

    uint64_t esds = box_begin(f, "esds");
    w_fullbox_hdr(f, 0, 0);
    uint8_t dec_spec_len = (uint8_t)m->asc_len;
    uint8_t dec_cfg_len  = (uint8_t)(13 + 2 + dec_spec_len);
    uint8_t es_desc_len  = (uint8_t)(3 + (2 + dec_cfg_len) + 3);
    w_u8(f, 0x03); w_u8(f, es_desc_len);
    w_u16(f, 2); w_u8(f, 0);
    w_u8(f, 0x04); w_u8(f, dec_cfg_len);
    w_u8(f, 0x40); w_u8(f, 0x15); w_u24(f, 0);
    w_u32(f, (uint32_t)m->audio_br); w_u32(f, (uint32_t)m->audio_br);
    w_u8(f, 0x05); w_u8(f, dec_spec_len);
    fwrite(m->asc, 1, m->asc_len, f);
    w_u8(f, 0x06); w_u8(f, 0x01); w_u8(f, 0x02);
    box_end(f, esds);
    box_end(f, mp4a);
    box_end(f, stsd);

    // stts (constant 1024 samples per AAC-LC frame)
    uint64_t stts = box_begin(f, "stts");
    w_fullbox_hdr(f, 0, 0);
    w_u32(f, 1);
    w_u32(f, (uint32_t)m->audio.count);
    w_u32(f, m->audio_frame_samples);
    box_end(f, stts);

    write_stsc_stsz_co64(f, &m->audio);
    box_end(f, stbl);
    box_end(f, minf);
    box_end(f, mdia);
    box_end(f, trak);
}

int mp4_finalize(Mp4Muxer* m) {
    if (!m || !m->fp || m->finalized) return 0;
    m->finalized = 1;

    if (m->video.count == 0 || !m->sps || !m->pps) {
        fclose(m->fp); m->fp = NULL;
        return 0;
    }

    uint64_t mdat_end = (uint64_t)FTELL64(m->fp);
    FSEEK64(m->fp, (int64_t)(m->mdat_start + 8), SEEK_SET);
    w_u64(m->fp, mdat_end - m->mdat_start);
    FSEEK64(m->fp, (int64_t)mdat_end, SEEK_SET);

    uint32_t def_delta = (uint32_t)(90000 / m->fps);
    if (def_delta == 0) def_delta = 3000;
    uint64_t v_dur_90k = 0;
    for (size_t i = 0; i < m->video.count; i++) {
        uint32_t d = (i + 1 < m->video.count)
            ? (uint32_t)(m->video.items[i + 1].pts - m->video.items[i].pts)
            : def_delta;
        v_dur_90k += (d > 0 ? d : 1);
    }

    int has_audio = (m->audio.count > 0 && m->asc_len > 0);
    uint64_t a_dur_sr = has_audio ? (uint64_t)m->audio.count * m->audio_frame_samples : 0;

    uint32_t v_dur_ms = (uint32_t)((v_dur_90k * 1000ULL) / 90000ULL);
    uint32_t a_dur_ms = has_audio ? (uint32_t)((a_dur_sr * 1000ULL) / (uint64_t)m->audio_sr) : 0;
    uint32_t mvhd_dur_ms = v_dur_ms >= a_dur_ms ? v_dur_ms : a_dur_ms;

    uint64_t moov = box_begin(m->fp, "moov");

    uint64_t mvhd = box_begin(m->fp, "mvhd");
    w_fullbox_hdr(m->fp, 0, 0);
    w_u32(m->fp, 0); w_u32(m->fp, 0);
    w_u32(m->fp, 1000);
    w_u32(m->fp, mvhd_dur_ms);
    w_u32(m->fp, 0x00010000);
    w_u16(m->fp, 0x0100);
    w_zeros(m->fp, 10);
    w_identity_matrix(m->fp);
    w_zeros(m->fp, 24);
    w_u32(m->fp, has_audio ? 3 : 2);
    box_end(m->fp, mvhd);

    write_video_trak(m, v_dur_ms, v_dur_90k, def_delta);
    if (has_audio) write_audio_trak(m, a_dur_ms, a_dur_sr);

    box_end(m->fp, moov);

    int ok = fflush(m->fp) == 0 && !ferror(m->fp);
    fclose(m->fp);
    m->fp = NULL;
    return ok;
}

void mp4_destroy(Mp4Muxer* m) {
    if (!m) return;
    if (m->fp) fclose(m->fp);
    free(m->sps);
    free(m->pps);
    free(m->video.items);
    free(m->audio.items);
    free(m);
}
