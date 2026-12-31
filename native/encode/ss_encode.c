// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris
// SimpleScanner's MP3 encoder, for the radios' streams. The encoder is LAME 3.100's (LGPL-2, unchanged,
// see lame/); this file only gives it the one shape the streams need and a plain call: mono, constant
// bitrate, no tags, the radio's 48 kHz sound in as floats, LAME's own resampler down to the stream's rate.
//
// One instance per stream. Not thread-safe per instance.
#include <stdarg.h>
#include <stdlib.h>
#include "lame/include/lame.h"

#if defined(_WIN32)
#define SS_API __declspec(dllexport)
#else
#define SS_API __attribute__((visibility("default")))
#endif

typedef struct {
    lame_global_flags *gf;
} ss_mp3;

// LAME writes its complaints to stderr by default; the caller learns of failure from the return values.
static void quiet(const char *format, va_list ap) { (void)format; (void)ap; }

SS_API void ss_mp3_free(ss_mp3 *m)
{
    if (!m) return;
    if (m->gf) lame_close(m->gf);
    free(m);
}

// A new encoder, or NULL if LAME refuses the rates, bitrate or channel count (1 mono, 2 joint stereo).
// in_rate: the samples given (48000); out_rate: the stream's (22050, or another MPEG rate); kbps: a Layer III bitrate.
SS_API ss_mp3 *ss_mp3_new_ch(int in_rate, int out_rate, int kbps, int channels)
{
    if (channels != 1 && channels != 2) return NULL;
    ss_mp3 *m = (ss_mp3 *)calloc(1, sizeof(ss_mp3));
    if (!m) return NULL;
    m->gf = lame_init();
    if (!m->gf) { free(m); return NULL; }
    lame_set_errorf(m->gf, quiet);
    lame_set_debugf(m->gf, quiet);
    lame_set_msgf(m->gf, quiet);
    lame_set_num_channels(m->gf, channels);
    lame_set_mode(m->gf, channels == 2 ? JOINT_STEREO : MONO);
    lame_set_in_samplerate(m->gf, in_rate);
    lame_set_out_samplerate(m->gf, out_rate);
    lame_set_VBR(m->gf, vbr_off);
    lame_set_brate(m->gf, kbps);
    lame_set_quality(m->gf, 5);              // LAME's own default; at these rates it costs little
    lame_set_bWriteVbrTag(m->gf, 0);         // a stream has no start to go back and write a header in
    lame_set_write_id3tag_automatic(m->gf, 0);
    if (lame_init_params(m->gf) < 0 || lame_get_out_samplerate(m->gf) != out_rate || lame_get_brate(m->gf) != kbps) {
        ss_mp3_free(m);
        return NULL;
    }
    return m;
}

SS_API ss_mp3 *ss_mp3_new(int in_rate, int out_rate, int kbps)
{
    return ss_mp3_new_ch(in_rate, out_rate, kbps, 1);
}

// The most bytes one call can give for n samples: LAME's own worst case.
SS_API int ss_mp3_room(int n) { return n + n / 4 + 7200; }

// Encode n samples (-1 to 1). The MP3 bytes ready so far go to out (cap bytes there, at least
// ss_mp3_room(n)); returns how many, often 0 while LAME fills a frame, or less than 0 on failure.
SS_API int ss_mp3_encode(ss_mp3 *m, const float *pcm, int n, unsigned char *out, int cap)
{
    if (!m || n < 0) return -10;
    if (n == 0) return 0;
    return lame_encode_buffer_ieee_float(m->gf, pcm, NULL, n, out, cap);
}

// Encode n interleaved stereo frames (2 * n floats, -1 to 1). Returns bytes ready, or less than 0 on failure.
SS_API int ss_mp3_encode_stereo(ss_mp3 *m, const float *pcm, int n, unsigned char *out, int cap)
{
    if (!m || n < 0) return -10;
    if (n == 0) return 0;
    return lame_encode_buffer_interleaved_ieee_float(m->gf, pcm, n, out, cap);
}

// The frames LAME still holds, padded out; the encoder can go on afterwards. Returns bytes, or less than 0.
SS_API int ss_mp3_flush(ss_mp3 *m, unsigned char *out, int cap)
{
    if (!m) return -10;
    return lame_encode_flush_nogap(m->gf, out, cap);
}

// LAME's version, for the About notices.
SS_API const char *ss_mp3_version(void) { return get_lame_version(); }
