#!/bin/sh
# SPDX-License-Identifier: GPL-3.0-or-later
# SPDX-FileCopyrightText: 2026 KC2RGW Chris
# Build the MP3 encoder for the radios' streams (LAME 3.100, LGPL-2, in lame/, with ss_encode.c) for this
# machine into native/encode/out. LAME's own configure is not used: lame/config.h stands in for it.
# macOS: one library for both Apple silicon and Intel. Windows: run in Git Bash with MinGW's gcc.
set -eu
cd "$(dirname "$0")"
mkdir -p out
L=lame/libmp3lame
SRC="ss_encode.c $L/bitstream.c $L/encoder.c $L/fft.c $L/gain_analysis.c $L/id3tag.c $L/lame.c $L/mpglib_interface.c
  $L/newmdct.c $L/presets.c $L/psymodel.c $L/quantize.c $L/quantize_pvt.c $L/reservoir.c $L/set_get.c $L/tables.c
  $L/takehiro.c $L/util.c $L/vbrquantize.c $L/VbrTag.c $L/version.c"
FLAGS="-O2 -std=gnu99 -w -DHAVE_CONFIG_H -Ilame -Ilame/include -I$L"
case "$(uname -s)" in
  Darwin)
    export MACOSX_DEPLOYMENT_TARGET="${MACOSX_DEPLOYMENT_TARGET:-14.0}"
    ${CC:-cc} $FLAGS -fvisibility=hidden -arch arm64 -arch x86_64 -dynamiclib -o out/libss_encode.dylib $SRC ;;
  MINGW*|MSYS*|CYGWIN*)
    ${CC:-gcc} $FLAGS -shared -static -o out/ss_encode.dll $SRC ;;
  *)
    ${CC:-cc} $FLAGS -fvisibility=hidden -fPIC -shared -o out/libss_encode.so $SRC -lm ;;
esac
ls -l out
