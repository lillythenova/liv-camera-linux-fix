#ifndef LIV_LINUX_ENCODER_H
#define LIV_LINUX_ENCODER_H

#include <stdint.h>

#ifdef _WIN32
#define LIV_API __declspec(dllexport)
#else
#define LIV_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct LivEncConfig {
    const void* output_path; // UTF-16 on Windows, UTF-8 on Linux
    int32_t width;
    int32_t height;
    int32_t framerate;
    int32_t video_bitrate;
    int32_t audio_sample_rate;
    int32_t audio_channels;
    int32_t audio_bitrate;
} LivEncConfig;

LIV_API int32_t     liv_enc_version(void);
LIV_API void*       liv_enc_create(const LivEncConfig* cfg, char* err_buf, int32_t err_buf_len);
LIV_API int32_t     liv_enc_write_video_rgba(void* ctx, const uint8_t* rgba, int32_t src_w, int32_t src_h, int32_t flip_y, uint64_t pts_us);
LIV_API int32_t     liv_enc_write_audio_f32(void* ctx, const float* samples, int32_t num_floats);
LIV_API int32_t     liv_enc_finalize(void* ctx);
LIV_API void        liv_enc_destroy(void* ctx);
LIV_API const char* liv_enc_last_error(void* ctx);

#ifdef __cplusplus
}
#endif

#endif
