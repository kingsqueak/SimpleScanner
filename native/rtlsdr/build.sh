#!/bin/sh
# SPDX-License-Identifier: GPL-3.0-or-later
# SPDX-FileCopyrightText: 2026 KC2RGW Chris
# Build librtlsdr (osmocom rtl-sdr, GPL-2.0-or-later, in rtl-sdr/) with libusb (LGPL-2.1-or-later, in libusb/)
# inside it, for RTL-SDR dongles, into native/rtlsdr/out. See UPSTREAM. Their own build systems are not used:
# config.h stands in for libusb's.
# macOS: one library for both Apple silicon and Intel. Windows: run in Git Bash with MinGW's gcc.
# Linux: not built; the packages depend on the system's librtlsdr.
#
# Exported are librtlsdr's functions and libusb_init, which RtlSdrNative.HoldLibusb needs: without it, unplugging
# a dongle while radios are being listed can hang the program on macOS.
set -eu
cd "$(dirname "$0")"
mkdir -p out
R=rtl-sdr/src
U=libusb/libusb
RTL="$R/librtlsdr.c $R/tuner_e4k.c $R/tuner_fc0012.c $R/tuner_fc0013.c $R/tuner_fc2580.c $R/tuner_r82xx.c"
USB="$U/core.c $U/descriptor.c $U/hotplug.c $U/io.c $U/strerror.c $U/sync.c"
FLAGS="-O2 -std=gnu11 -w -Drtlsdr_EXPORTS -I. -I$U -I$U/os -Irtl-sdr/include"
case "$(uname -s)" in
  Darwin)
    export MACOSX_DEPLOYMENT_TARGET="${MACOSX_DEPLOYMENT_TARGET:-14.0}"
    ${CC:-cc} $FLAGS -fvisibility=hidden -arch arm64 -arch x86_64 -dynamiclib -install_name @rpath/librtlsdr.dylib \
      -Wl,-exported_symbol,_rtlsdr_\* -Wl,-exported_symbol,_libusb_init -o out/librtlsdr.dylib \
      $RTL $USB $U/os/darwin_usb.c $U/os/events_posix.c $U/os/threads_posix.c \
      -lobjc -framework IOKit -framework CoreFoundation -framework Security ;;
  MINGW*|MSYS*|CYGWIN*)
    ${CC:-gcc} $FLAGS -shared -static -o out/rtlsdr.dll \
      $RTL $USB $U/os/events_windows.c $U/os/threads_windows.c $U/os/windows_common.c \
      $U/os/windows_usbdk.c $U/os/windows_winusb.c ;;
  *)
    echo "librtlsdr is the system's on Linux (librtlsdr2, librtlsdr0 or rtl-sdr)" >&2
    exit 0 ;;
esac
ls -l out
