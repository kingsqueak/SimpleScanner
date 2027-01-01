# SimpleScanner

A desktop communications scanner for SDRplay RSP receivers and RTL-SDR dongles, for Windows, macOS and Linux
(.NET 10, Avalonia). Early days: an analogue receiver with a fast scan, the first five
digital voice modes, tone squelch, several radios at once, and P25 trunked systems (Phase 1 and Phase 2).

> **RSPduo owners: testers wanted.** From 0.6.0 the RSPduo is supported as one receiver, with its
> three inputs. It was written from SDRplay's API specification and has not yet been tried on a
> real RSPduo. If you have one, please try it and report what works and what doesn't in
> [Issues](https://github.com/kingsqueak/SimpleScanner/issues); see [The RSPduo](#the-rspduo) for what to try.

<p align="center">
  <img src="docs/screenshots/main-window.png" width="820"
       alt="SimpleScanner with two radios: the RSPdx in trunk mode with Multi on, following a P25 call on the Manchester simulcast site with the talkgroup and radio ID decoded, and the RSP1 scanning in Multi Monitor, holding a fire dispatch channel for its reply; below, the Scan, Audio and Tune cards and the Trunk tab with the talkgroups and the recent calls">
</p>

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/light-one-radio.png" alt="The Light look with one radio: the large display on a fire dispatch channel with its PL tone, the Scan, Audio (with TSQL) and Tune cards, and the Channels tab"></td>
    <td width="50%"><img src="docs/screenshots/groups-tab.png" alt="The Dark look with one radio on the Groups tab: user, location and tag groups with ticks, and the In the scan list with its up and down arrows"></td>
  </tr>
  <tr>
    <td>The Light look with one radio, on the Channels tab. The display stays dark like a scanner's LCD.</td>
    <td>The Groups tab: tick groups to scan; In the scan lists their frequencies. Click one to tune it, or step through them with ▲ ▼.</td>
  </tr>
  <tr>
    <td colspan="2"><img src="docs/screenshots/channel-editor.png" alt="The channel editor, filtered to one town, with a channel's fields open for editing, its tone filter ticked, and the Import and Export buttons at the top"></td>
  </tr>
  <tr>
    <td colspan="2">The channel editor: filter, edit any field, tick a channel's tone filter for TSQL, put channels in groups, load them from RadioReference, or export and import everything stored.</td>
  </tr>
</table>

The picture at the top is two radios at once: the RSPdx follows a P25 trunked site in trunk mode with
Multi on, playing a call with its talkgroup and radio ID decoded, while the RSP1 scans in Multi Monitor
and holds a fire dispatch channel for the reply. The Trunk tab shows the site's control channel, the
talkgroups and the recent calls with what became of each.

## What works now

- AM (airband, AM broadcast), narrow FM (public service, marine, weather, amateur) and
  broadcast FM, in stereo when the station sends it
- Tuning by typing a frequency, by step buttons, or by rolling the mouse wheel over a digit
- Mode, filter and step chosen from a United States band plan, or by hand
- Squelch, a level bar, and automatic front-end gain
- HDR mode below 2 MHz on an RSPdx or RSPdx-R2 with the simplersp driver, for AM broadcast and
  longwave AM: on unless switched off, with a choice of width (tried on an RSPdx, not on an RSPdx-R2)
- An EQ (six bands, with its curve) and a compressor, the same for every radio and switched on for
  each radio on its own, with presets, from a gentle speech lift to a hard 12:1 levelling
- Tone squelch (TSQL): CTCSS, DCS and P25 NAC decoding, and per-channel tone filters
- Stored channels in groups (a channel can be in several), a scan over the groups chosen that
  looks at several megahertz at a time, and a search between two frequencies, with quick range
  buttons you can add to, change and put in your own order
- Signal Hunter: a search logs every frequency it stops on that you have not stored, with the
  tone, DCS code, NAC or digital format heard, for you to look over, ignore, or save to a group;
  a silent hunt through several ranges stops on each signal only long enough to tell what it is;
  your county's RadioReference listings, fetched into the hunter's own file, say whose they may be
- Listening from another device: a built-in stream server (off until switched on) serves each
  radio's sound as joint stereo MP3 on your network, with a responsive desktop and phone web
  interface featuring 4-slot Multi Monitor LCD displays, separate per-receiver Last Heard pages,
  per-receiver scan frequency/group/parameter controls, and stream titles for players such as VLC.
  Without a password the browser checks keep other web sites out (Host/Origin and a per-run token),
  but anyone on your network can still open the page and control the scanner; set a password on a
  shared network.
- Feeds to a server: send any radio to an Icecast server or to your Broadcastify feed (Broadcastify's
  16 kbps format fixed for you), with titles, reconnecting by itself
- RTL-SDR dongles, alone or beside an RSP, from 0.8.0 (see "RTL-SDR dongles" below)
- Several radios at once, each with its own display, groups and scan (see "Several radios" below)
- Multi Monitor: a scan that finds several active channels within one tuning of the radio plays
  up to four at once, each from its own place between the speakers (see "Multi Monitor" below)
- The controls used all the time (Scan, Tune, Audio) always in view under the display; groups,
  channels, search, trunk mode, sound (EQ and compressor), radio and app settings in tabs below them. The cards go from one row
  to two, and the Radio and Settings tabs' cards one under another, as the window narrows
- Small screens, such as a 1024 × 600 touch screen: the window can be made as small as about
  720 × 420, and scrolls rather than squeezing what it shows. **Interface size** (Settings: Auto,
  80% to 125%) draws it all smaller or larger; Auto picks 90% or 80% on a small screen
- On the Groups tab, the frequencies of the groups chosen ("In the scan"), each with a tick to take
  it in or out of the selected radio's scan. A change of tick is taken up by a running scan at once. Click a frequency
  to end the scan and tune to it, or step through the ticked ones with the ▲ ▼ arrows
- Light and Dark: the window follows the macOS appearance, or keeps to one (Settings); the
  display stays dark like a scanner's LCD, or follows the Light look
- Import of RadioReference frequency downloads (the CSV file of a county or an agency), and a
  channel editor: filter the list, edit any field, put channels in groups, and a groups editor
  to make, rename and delete groups (a group made there stays, empty, until channels are put in it)
- Export and import of everything stored (the channel editor's **Export…** and **Import…**): the
  channels, the groups and the trunked systems with their talkgroup ticks, in one JSON file, for a
  backup or another computer. Import adds to what is stored or replaces it (what was there is first
  written aside). Export and import with the same version of SimpleScanner: a file from another
  version is read with a warning, and a newer layout is refused
- A duplicate checker in the channel editor: lists the channels stored more than once (same
  frequency and name, with or without the description, or the same frequency alone), set by set
  with every field, to edit them apart or select the extras and delete them
- A RadioReference browser (the channel editor's "RadioReference online…" button): sign in with
  your own radioreference.com account, give a ZIP code or choose a country, state and county,
  tick the categories and agencies wanted in the tree of what that place has, and load them
  as stored channels. A Show button in the password box shows what was typed (a keyboard set to
  another layout puts other symbols on some keys). What is fetched is kept on the computer for a week. Telemetry channels are
  stored unticked. A P25 trunked system ticked there is loaded whole (sites, frequencies and
  talkgroups) for trunk mode
- Scan groups the program makes by itself, beside the ones you make: one for each tag in use
  (Fire Dispatch, Law Tac…) and one for each location (a town where RadioReference lists a
  county by town, otherwise the county, "statewide" or "nationwide")
- What is stored about a channel is on the display when the scanner is on it: its name, whose
  it is, and its tag, tone or code, station class, repeater input and callsign
- P25 Phase 1 (conventional): decoded speech, with the NAC, talkgroup and radio ID on the display
- Trunk mode for P25 trunked systems: the radio follows a site's control channel and the calls
  of the talkgroups ticked, Phase 1 and Phase 2 (see below)
- DMR (Tier II conventional: repeaters, and mobiles heard directly): decoded speech, with the
  color code, time slot, talkgroup, radio ID and talker alias. It follows one of the two time
  slots at a time: the first with a call
- NXDN (conventional, both speeds: 4800 bit/s in 6.25 kHz channels and 9600 bit/s in 12.5 kHz):
  decoded speech, with the RAN, talkgroup and radio ID. Calls in NXDN's full-rate voice mode are
  shown and not decoded
- D-STAR digital voice: decoded speech, with the callsigns (who is sending, who is called, which
  repeater) and the transmission's short text message. A transmission joined after its start
  is picked up at the next sync pattern, within half a second
- C4FM (Yaesu System Fusion): decoded speech in the usual DN mode, in full-rate voice (VW) and
  in the other voice and data mode, with the callsigns (who is sending, who is called, which
  repeater) and the digital group ID. A transmission can be joined at any frame
- Encrypted calls are shown and stay silent
- Cellular telephone bands are blocked
- A Help window (the ? button beside the tabs, or the Help menu): getting started, every tab, the two
  ways of loading from RadioReference, several radios, and the hardware. Its text is
  `src/SimpleScanner/Assets/help.md`
- An About window (Help menu, or the application menu on macOS) with the version, licence and credits
- A check for a newer release: once at each start and from **Check for updates** in About, the app
  asks GitHub's releases API for the latest version and, if it is newer, shows a link to its page
  beside the tabs. Nothing is downloaded or installed, and nothing is sent but the request

Tone squelch (**TSQL**, beside the squelch): CTCSS (PL) tones, DCS (DPL) codes and P25 NACs are
decoded, and a channel whose **Tone filter** is ticked in the channel editor is heard only when its
signal carries its tone, code or NAC; channels without it are heard as before, and with TSQL off
everything is heard. Not yet: a DMR color code in the tone field is shown, not used to filter.
Trunked-system frequencies in a CSV download are stored unticked (trunked
systems are followed in trunk mode, loaded from RadioReference online).

### Trunk mode

A trunked system's control channel says which talkgroup has been given which voice frequency. In
trunk mode a radio listens to one site's control channel, goes to the voice frequency of each call
to a ticked talkgroup, and comes back after it.

- What it follows: P25 trunked systems whose sites have an FDMA (Phase 1) control channel,
  simulcast sites included; Phase 1 voice calls; and Phase 2 (TDMA) voice calls, each on its time
  slot. Phase 2 speech uses the AMBE+2 codec; without it the calls are shown, silent.
- What it does not: sites with a TDMA control channel, encrypted calls (logged, not followed),
  calls from one radio to another, patches and regroups as such, and trunked systems that are not
  P25 (DMR Tier III, Motorola Type II, EDACS, NXDN trunking and the others).
- Loading a system: Channel editor → RadioReference online…, tick the P25 system under
  "Trunked systems" and press Load. Talkgroups RadioReference marks as all encrypted come unticked.
- Starting it: on the Trunk tab choose the system and the site heard best, and press Trunk (or the
  Trunk button on the Scan card with one radio, in a radio's strip, or in the small window). Choosing another site
  in trunk mode moves there at once. Trunk mode and a scan stop each other. A radio left in trunk
  mode starts in it again.
- Each radio has its own system and site: two radios can be in trunk mode at once, on two systems,
  two sites or the same one. The talkgroup ticks belong to the system, so radios on it share them.
- The Trunk tab shows what the engine is doing and what the site says of itself (NAC, WACN,
  system, RFSS and site, messages a second, and in its tip the neighbouring sites), the talkgroups
  under their categories with a tick each and one for each category, a Hold button that follows
  only the talkgroup of the current or last call, and the recent calls with what became of each:
  heard, busy (another call was being followed), not ticked, encrypted, lost (followed, no speech
  came) or no voice codec (a Phase 2 call in a build without AMBE+2).
- One radio does both: it is placed to hold the control channel and as many of the site's voice
  frequencies as fit in its 6.4 MHz, and retunes to a call outside that and back.
- With Multi on, trunk mode follows up to four calls at once, each in a row and place of its own
  as in Multi Monitor. A conversation keeps its row through the Multi hang time; a call outside
  the 6.4 MHz is followed only when no other is held.

### Several radios

With more than one radio plugged in (RSPs, RTL-SDR dongles or both), the scanner can run them together. At each
start it lists the receivers it finds, with those used last time ticked; tick the ones wanted, and only those are run
and shown. "Use these next time without asking" skips the list; "Ask at start" on the Radio tab brings it back.
Each radio, the first included, runs in a helper process of its own, started and ended by the
program (the SDRplay API gives a process one radio, and a radio whose USB link jams is restarted in
a fresh helper, with its scan or trunk mode; switched off meanwhile, it stays off).

- Each radio has a strip at the top of the window: power, frequency, channel, mode, level, and its
  own Scan, Multi, Trunk, Skip and Avoid buttons. Click a strip, or its name after "Controls for"
  above the deck, to select that radio. The Tune and Audio cards and the tabs work the radio
  selected; selecting another leaves the others' scan or trunk mode running. There is no Scan card
  with several radios: each strip has those buttons, which leaves the window room for two strips
  in Multi Monitor and the tabs. In a strip narrower than 1000 the buttons sit on its level line.
- Each radio has its own ticked groups and its own "In the scan" ticks. The groups shown on the Groups tab are those of the radio
  selected, and the tab says whose they are.
- A strip's Scan starts and stops that radio and leaves the others as they are: one can sit on a
  fixed station while another scans or follows a trunked system. Each radio scans the channels ticked for it in its own groups,
  whatever the others scan: radios given the same groups both scan them.
- A Scan tick changed on Groups or Channels is for the selected radio only; one changed in the
  channel editor is for every radio.
- Each radio keeps its own settings (antenna, gain, squelch, volume and the rest) under its serial
  number, and has a Pan slider on the Radio tab to put its sound to the left or the right.
- The small window shows every radio's strip, each with its own buttons; a name or description
  cut short there is shown whole when the pointer rests on it.

With one radio the window is as it was, with the one large display. Another radio plugged in but not
in use can be taken in its place at once: choose it in the Receiver box on the Radio tab and press
"Change over to this radio now".

### RTL-SDR dongles

From 0.8.0 an RTL-SDR dongle works as an RSP does: it scans, searches, hunts, decodes and follows
trunked systems, alone (the SDRplay API is then not needed) or beside an RSP. Its gain modes, AGCs,
sample rate, tuner filter, HF reception and correction are on the Radio tab.

- It watches about 2 MHz from one tuning against an RSP's 6.4, and retunes more slowly: over wide
  ranges it scans at a little over half an RSPdx's speed on a Mac (from 0.8.1; R820T tuner), and more slowly on
  Linux, whose own librtlsdr takes longer to retune. It does best on channels that lie close together.
- **macOS**: nothing to install. **Windows**: give the dongle the WinUSB driver once, with
  [Zadig](https://zadig.akeo.ie). **Linux**: the packages install librtlsdr with them.
- Tried with a Nooelec NESDR SMArt v5 (R820T tuner) beside an RSPdx, on macOS. Reports on other
  dongles, and on Windows and Linux, are welcome.
- The bias T, for dongles that have one, is a switch on the Radio tab, off until you switch it on.

### The RSPduo

From 0.6.0 the RSPduo runs as one receiver, in its single-tuner mode, with the same sample rate and
filters as the other models (about 6.4 MHz watched from one tuning). Its two tuners cannot yet be
run as two receivers at once.

- The Radio tab's Antenna offers its three inputs: **Tuner 1 50 Ω**, **Tuner 1 Hi-Z** (for HF and
  medium wave below 60 MHz, with gain steps 0 to 4) and **Tuner 2 50 Ω**.
- Tuner 1's two inputs switch at once; moving to or from Tuner 2 opens the radio again on the other
  tuner, which takes a second or two.
- Bias T is on Tuner 2 only. The MW/FM broadcast notch works on every input.
- The log (`SimpleScanner.log`: in `~/Library/Logs` on macOS, the settings folder on Windows and
  Linux) records what the radio offered at the start, the tuner and input used, and any change the
  radio refused.

**Not yet tried on a real RSPduo.** Reports from owners are what will settle it. Please try:

1. receiving on each of the three inputs;
2. changing the input while the radio is running;
3. moving the gain slider with Auto gain off, on a 50 Ω input and on Hi-Z;
4. bias T on Tuner 2, and the MW/FM notch;

and open an [issue](https://github.com/kingsqueak/SimpleScanner/issues) with what happened and the
log attached.

### Multi Monitor

With the Multi button on (each radio has its own), a scan or search that finds several active
channels in the stretch of band the radio watches from one tuning (about 6.4 MHz) plays up to four
of them at once. Each is placed between the speakers (33% left, 33% right, hard left, hard right);
a signal heard alone plays in the centre and glides to its place when another starts. During the
scan the radio's display gives way to four rows, one per place, with the channel, its details, its
level, a lamp (RX while heard, WAIT while kept for a reply) and its own Skip and Avoid.

- After a signal drops its row keeps the channel for the Multi hang time (Settings, 2 to
  15 seconds), so that a reply is heard on the same row.
- Resume after (Settings) limits the whole stay in one stretch of band in this mode.
- A strong signal's spill onto the channels beside it is not given a row of its own.
- The main Skip leaves the whole stretch; the main Avoid is not used in this mode.
- Digital voice is decoded on each row.
- A radio's Pan is applied on top of the places; keep it in the middle for the full spread.

### The RadioReference web service

The browser uses RadioReference's database web service, which needs the user's own RadioReference
account with a Premium subscription. It also needs SimpleScanner's application key, which tells
RadioReference which program is asking. The key is not in this repository: a build takes it from the
environment variable `RADIOREFERENCE_KEY` or a git-ignored file `radioreference.key` at the top of the
repository and puts it in the program; the release packages are built with it (a GitHub Actions
secret). A build without it shows the browser but cannot use the service; CSV import works either
way. With "Remember user name and password" ticked, the password is kept in the macOS login keychain,
the Windows Credential Manager, or on Linux a file `radioreference.login` beside the settings,
readable only by the user. Answers are kept in the program's database,
`simplescanner.db` (SQLite) beside the settings: the same file that holds the stored channels (table
`channels`), whether or not a RadioReference account is used. A `memories.json` from an earlier
version is read into it at the first start and put aside as `memories.json.moved-into-database`.

### The AMBE speech codecs

DMR, NXDN, P25 Phase 2 and System Fusion (DN mode) speech is coded with AMBE+2, which is covered by a patent (US 8,359,197, listed as in force
until May 2028). The decoder (mbelib) is therefore a library of its own, `native/ambe`, and a
build can leave it out:

    dotnet build -p:IncludeAmbe=false
    NO_AMBE=1 scripts/make-dmg.sh

The packages on the Releases page include it. Without it the scanner still follows these signals and shows who is talking; the display says
"no voice codec" and the call is silent.

D-STAR uses the older AMBE codec, whose patents have run out. Its decoder is mbelib's too and
lives in the same library, so a build without the library has no D-STAR speech either.

## What you need

- An SDRplay RSP or an RTL-SDR dongle. Among RSPs: an RSPdx or RSPdx-R2 (other single-tuner RSPs stream too). Several can be used at once;
  an RSPdx and an RSP1 together are what has been tried
- The RSPduo works as one receiver (single-tuner mode) with its three inputs, from 0.6.0. Not yet
  tried on a real RSPduo: owners' reports are wanted (see [The RSPduo](#the-rspduo))
- For an RSP, simplersp, an optimized driver that comes with the app (from 0.9.0), or the SDRplay API
  3.x, from <https://www.sdrplay.com/api/>, which does not. simplersp is used on macOS and
  Linux and the API on Windows, where it has to be installed; **RSP driver**, in the list of receivers
  at start and on the Radio tab, changes over. For a dongle, see
  [RTL-SDR dongles](#rtl-sdr-dongles).

## Installing

The packages are on the [Releases](https://github.com/kingsqueak/SimpleScanner/releases) page.
For an RSP on Windows, install the SDRplay API first; elsewhere it is optional.

- **macOS 14 or later**: `SimpleScanner-<version>-arm64.dmg` for Apple silicon, `-x64.dmg` for an
  Intel Mac. Drag SimpleScanner to Applications. It is not notarized by Apple: the first time,
  open System Settings > Privacy & Security and press **Open Anyway**.
- **Windows 10 or 11 (x64)**: `SimpleScanner-<version>-win-x64-setup.exe` installs for your user
  only, with no administrator password. It is not code-signed, so SmartScreen warns the first time
  (More info > Run anyway).
- **Linux, x86-64 or arm64** (arm64 includes a Raspberry Pi 4 or 5 with 64-bit Raspberry Pi OS):
  the `.deb` for Debian, Ubuntu and Raspberry Pi OS (`sudo apt install ./simplescanner_*.deb`), the
  `.rpm` for Fedora and openSUSE, the `.pkg.tar.zst` for Arch. The command is `simplescanner`.

Settings and stored channels are kept in `~/Library/Application Support/SimpleScanner` (macOS),
`%LOCALAPPDATA%\SimpleScanner` (Windows) or `~/.local/share/SimpleScanner` (Linux).

So far SimpleScanner has been used with radios on macOS only. The Windows and Linux packages are
built and started by the CI, but not yet tried with a radio: reports are welcome.

## Building

    dotnet build
    dotnet test
    dotnet run --project src/SimpleScanner            # add "-- --start" to switch the radios on at launch, without asking which
    scripts/make-dmg.sh [osx-arm64|osx-x64]            # macOS app and DMG
    scripts/make-linux.sh                              # deb, rpm and Arch packages for this machine
    scripts/make-windows.sh                            # Windows program folder (Git Bash, MinGW gcc)

The native libraries are built by the first `dotnet build` on macOS and Linux (on macOS for both
Apple silicon and Intel; on Windows `scripts/make-windows.sh` builds them with MinGW's gcc); they
need a C compiler (gcc or clang): audio output (`native/audio`, miniaudio behind a small C shim),
digital voice (`native/digital`, P25, DMR, NXDN and D-STAR), the MP3 encoder for the streams
(`native/encode`, LAME), the AMBE+2 decoder (`native/ambe`), the simplersp driver for RSPs
(`native/simplersp`; a C++ compiler, and on Linux `libusb-1.0-0-dev` and `pkg-config`; left out with
`-p:IncludeSimpleRsp=false`, or `NO_SIMPLERSP=1` for the package scripts) and, on macOS and Windows, librtlsdr with
libusb (`native/rtlsdr`; on Linux install the system's, `librtlsdr2` or `librtlsdr0`). After
changing C code, run that library's `build.sh` again. The packages are built by the Packages
workflow (`.github/workflows/packages.yml`), run by hand.

`tools/rsp-bench` measures the radio without the window: sample throughput and retune times,
`rsp-bench listen <MHz> [seconds]` to run the receiver on one frequency,
`rsp-bench hunt <from MHz> <to MHz> [seconds] [squelch]` to list what is on the air in a range
and what kind of signal each is, `rsp-bench scan [seconds] [squelch]` to scan the stored channels,
`rsp-bench tsql [seconds] [squelch]` to show the tones and codes heard, and
`rsp-bench trunk <system> <site> [seconds] [--multi]` to follow a trunked site. It needs the app
closed, since only one program can hold a radio.

## Licence

Copyright (C) 2026 KC2RGW Chris. SimpleScanner is free software under the GNU General Public
License, version 3 or (at your option) any later version: GPL-3.0-or-later, see [LICENSE](LICENSE).

It includes miniaudio (`native/audio/miniaudio.h`, public domain or MIT-0, its authors' choice);
a part of RadioFoundry for the digital voice receivers (`native/digital/radiofoundry`, MIT, with an
IMBE dequantizer from mbelib, ISC); a voice bit table from DSD in the D-STAR receiver (ISC); the
mbelib AMBE decoders (`native/ambe/mbelib`, ISC); the LAME MP3 encoder (`native/encode/lame`,
LGPL-2); [simplersp](https://github.com/kingsqueak/simplersp) with libmirisdr (`native/simplersp`,
GPL-2.0-or-later); and librtlsdr (`native/rtlsdr/rtl-sdr`, GPL-2.0-or-later) with libusb (`native/rtlsdr/libusb`,
LGPL-2.1-or-later). The app is built on Avalonia, SkiaSharp,
CommunityToolkit.Mvvm and Microsoft.Data.Sqlite with SQLite, and uses the Inter typeface. Their
notices ship with the app in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

The release packages include the AMBE decoders; see "The AMBE speech codecs" above for the
patent and for how to build without them.

SDRplay and RSP are SDRplay's names; RadioReference is RadioReference.com's. SimpleScanner is not
connected with either. Made by KC2RGW. Bug reports and suggestions are welcome in
[Issues](https://github.com/kingsqueak/SimpleScanner/issues).
