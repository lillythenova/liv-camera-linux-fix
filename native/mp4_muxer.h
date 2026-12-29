#ifndef MP4_MUXER_H
#define MP4_MUXER_H

#include <stdint.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct Mp4Muxer Mp4Muxer;

Mp4Muxer* mp4_create_utf16(const uint16_t* path_utf16, int32_t width, int32_t height, int32_t fps,
                           int32_t audio_sample_rate, int32_t audio_channels, int32_t audio_bitrate);
Mp4Muxer* mp4_create_utf8(const char* path_utf8, int32_t width, int32_t height, int32_t fps,
                          int32_t audio_sample_rate, int32_t audio_channels, int32_t audio_bitrate);

void mp4_set_audio_config(Mp4Muxer* m, const uint8_t* asc, size_t asc_len, uint32_t frame_samples);
int  mp4_write_video_annexb(Mp4Muxer* m, const uint8_t* data, size_t len, uint64_t pts_us);
int  mp4_write_audio_frame(Mp4Muxer* m, const uint8_t* data, size_t len);
int  mp4_finalize(Mp4Muxer* m);
void mp4_destroy(Mp4Muxer* m);

#ifdef __cplusplus
}
#endif

#endif
