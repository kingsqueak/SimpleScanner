# Getting started

SimpleScanner is a communications scanner for SDRplay RSP receivers and RTL-SDR dongles. It receives AM, narrow FM and broadcast FM, decodes five digital voice modes, keeps your channels in groups, scans them quickly, follows P25 trunked systems (Phase 1 and Phase 2), and can run several radios at once.

It can also shape the sound with an EQ and a compressor, hunt the bands for signals you do not know yet and log them, and send each radio's sound to a phone or another computer on your network, or to an Icecast server or a Broadcastify feed.

## What you need

- An SDRplay RSP receiver or an RTL-SDR dongle, and an antenna (see **Hardware**).
- For an RSP: nothing more on a Mac or on Linux, where **simplersp**, a driver that comes with the app, is used. On Windows: the SDRplay API, version 3. It is SDRplay's own software and is not part of SimpleScanner: download its installer from sdrplay.com/api and run it before the first start. The other driver can be chosen in the list of receivers at start or on the **Radio** tab (see **RSP driver** under **The Radio tab**). A dongle needs neither.
- For a dongle: nothing more on a Mac; on Windows its driver has to be set once, and on Linux there are two things to know (see **RTL-SDR dongles** under **Hardware**).
- For the RadioReference browser only: your own radioreference.com account with a Premium subscription (see **RadioReference**).

## The first start

- **Mac** (macOS 14 or later; the arm64 disk image for Apple silicon, x64 for Intel): open the disk image and drag SimpleScanner to Applications. The app is not notarized by Apple, so macOS refuses it the first time. Open System Settings > Privacy & Security, find the line about SimpleScanner, and press **Open Anyway**. This is needed once.
- **Windows** (10 or 11, x64): run the setup program. It installs for your user only, with no administrator password. It is not code-signed, so SmartScreen warns the first time: More info > Run anyway.
- **Linux** (x86-64 or arm64, a Raspberry Pi 4 or 5 with 64-bit Raspberry Pi OS included): install the package for your system, for example `sudo apt install ./simplescanner_*.deb`, and start it from the menu or with `simplescanner`.
- So far the app has been used with radios on macOS only; on Windows and Linux it is new. Reports are welcome at github.com/kingsqueak/SimpleScanner/issues.
- Close any other SDR program first (SDRconnect, SDRuno, CubicSDR…). A radio can be used by one program at a time. An RSP that another program holds is not listed; an RTL-SDR dongle is listed, but will not start.
- At each start the app lists the receivers it finds and asks which to use: see **Choosing receivers at start** under **Several radios**.

## Hear something in five steps

- Plug the radio in and start SimpleScanner. With more than one radio plugged in, it asks which to use.
- Press the round power button on the display. It turns green when the radio is running.
- In the **Tune** box under the display, type a frequency in MHz and press Enter. A NOAA weather channel (162.400 to 162.550) or a broadcast FM station is a good first test.
- Slide **Squelch** until the green mark on the level bar sits just above the bar's resting level. The RX lamp lights when the squelch opens.
- Set **Volume**. On an RSPdx or RSPduo, check on the **Radio** tab that **Antenna** is the socket your antenna is on.

## Then fill it with channels

- Open the **Channel editor** (at the right end of the tab row) and load the frequencies for your area: **Import…** for a downloaded CSV file, or **RadioReference online…** to browse by place. **RadioReference** explains both.
- Or tune to something by hand and keep it with **Store**.
- Tick the groups you want on the **Groups** tab and press **Scan**.

# The display

The display shows what a scanner shows: the frequency, the channel's name and whose it is, the mode, and the signal level.

- **Power button**: starts and stops the radio. Green when running.
- **Frequency**: roll the mouse wheel over a digit to tune by that digit, or click a digit's top or bottom half to step it.
- **Level bar**: the signal on the channel. The green mark is where the squelch opens.
- **RX**: lit while the squelch is open.
- **OVERLOAD**: the radio's front end has more signal than it can take. With Auto gain on, the scanner steps the gain down by itself.
- **ENCRYPTED**: the call is encrypted. It is shown and stays silent.
- **MUTE** and **STEREO**: the speaker is muted; a broadcast FM station is being received in stereo.
- For a stored channel the display also shows its tag, tone or code, station class, repeater input and callsign. For digital voice it shows who is talking (see **Digital voice**).

## The small window

The button with two arrows shrinks the window to the display alone, with Mute, Scan, Multi, Trunk, Skip and Avoid under it. The same button, or **Full window**, brings the full window back. Each view remembers its own size and place.

- With several radios the small window shows each radio's strip, with its own Scan, Multi, Trunk, Skip and Avoid; the row of buttons under them works the radio selected. The two-arrow button is then at the right end of the tab row.
- A channel name or description too long for its line is cut short; rest the pointer on it to read the whole of it.

## A small screen

The full window can be made as small as 720 × 420 or so. Where it is smaller than its contents need, it scrolls rather than squeezing them: scroll down for the tabs. **Interface size** on the Settings tab draws it all smaller, so that more fits before it has to scroll; **Auto** does so by itself on a small screen. In a narrow window the deck's cards go one under another, and so do the Radio and Settings tabs' cards.

# Tuning and listening

The controls used all the time sit under the display, always in view, in three cards: **Scan**, **Tune** and **Audio**. In a narrow window Tune moves under the other two and keeps its controls on one line.

What is used less, or takes more setting up, is in the tabs below them: **Groups**, **Channels**, **Search**, **Trunk**, **Radio** and **Settings**. The **Channel editor** and **?** (Help, also **Help › SimpleScanner Help** in the menu bar) at the right end of the tab row open windows of their own.

## Tune

- Type a frequency in MHz and press Enter. The receiver covers 0.1 to 2000 MHz (an RTL-SDR dongle, to 1766 MHz).
- The arrow buttons move one step. **Step** sets the size; Auto uses the usual channel spacing of the band.
- Or tune on the display's digits with the mouse wheel.
- **Store** keeps the frequency on the display: it opens the **Channels** tab with the name box ready.

## Mode and filter

- **Auto** takes the mode and filter from a United States band plan: AM on the airband, the military airband, CB and below 27 MHz, FM elsewhere.
- **AM**, **NFM** (narrow FM: public service, business, marine, weather, amateur) and **WFM** (broadcast FM) set it by hand.
- **Stereo** receives broadcast FM in stereo when the station sends it. Mono is quieter on a weak station.
- **Filter** is the channel filter, the row of buttons after Stereo. Use the narrow one where channels are 12.5 kHz (FM) or 8.33 kHz (AM) apart.
- There is no SSB or CW reception.

## AM broadcast and longwave

- Tune in MHz: 1030 kHz is **1.03**. With Mode on **Auto** the mode here is AM.
- On the **Radio** tab, choose the antenna socket your low-frequency antenna is on, and switch the **MW/FM notch** off: it takes out the AM broadcast band.
- An RSPdx or RSPdx-R2 with the simplersp driver uses **HDR mode** here, and **HDR** shows under the display. Its switch and its width are on the **Radio** tab (see **The Radio tab** under **Settings**).
- Set **Squelch** again after coming down from above 2 MHz: levels read higher in HDR mode.
- Only AM can be received here. Many signals below 500 kHz are Morse or data (utility stations, NAVTEX, time signals) and need SSB or CW reception, which the app does not have. A navigation beacon can be heard only if it sends its Morse as a tone on an AM carrier.
- For longwave, SimpleHPSDR suits much better: it has SSB and CW and a spectrum display, and works the same RSP receivers and RTL-SDR dongles, HDR mode included. It is free as well: github.com/kingsqueak/SimpleHPSDR. Close SimpleScanner first, or leave that radio switched off here: one program at a time can hold it.
- Noise from motors, heat pumps, switching supplies and lights is strong at these frequencies, and HDR mode does not take it away. An antenna further from the house helps most.

## Audio and squelch

- **Volume** and **Mute**. Mute silences the speaker without touching the volume.
- **EQ** switches the EQ and compressor on or off for this radio. What they do is set on the **Sound** tab, the same for every radio. See **EQ and compressor** below.
- **Squelch**: set the green mark just above the bar's resting level. All the way left is squelch off.
- **Auto** squelch also stays shut on noise, however strong: a channel must be above the mark and carry a clean signal. Useful when one squelch setting has to serve quiet and noisy bands.
- **TSQL** is tone squelch. See **Tone squelch (TSQL)** below.

## EQ and compressor

The **Sound** tab shapes the sound before the volume: an EQ to take out what you do not want to hear (CTCSS tones, rumble, hiss) and lift what you do, and a compressor that brings loud and quiet transmissions closer to one level. The settings are the same for every radio; each radio switches them on with its own **EQ** button on the Audio card. They start off.

- **Where it starts**: a radio's **EQ** button starts off, so nothing changes until you press it. The first time you do, the Sound tab is set to the **Speech clarity** curve and the compressor's **One knob** at 50%, a moderate setting for speech.
- The line under the presets says whether the radio selected has its EQ button on ("On for …", or "Off for …: switch it on with EQ on the Audio card").
- **Presets**: one click sets a starting point, which you can then change.
  - **Flat** turns every EQ band off.
  - **Speech clarity** cuts below 250 Hz, takes a little boom out around 450 Hz and lifts 2.5 kHz for the consonants.
  - **Cut hiss** cuts below 200 Hz and above 3.2 kHz and softens the top from 2.2 kHz, where a weak FM signal is mostly hiss.
  - These three change the EQ only (and switch the EQ in, if it was left out); the compressor stays as it was.
  - **Hard level 12:1** sets both: the low end cut to take out PL tones, a dip in the low middle, a lift at 2.75 kHz, and a hard compressor under **Full controls** (threshold −32.3 dB, ratio 13.2:1, attack 0.89 ms, release 335 ms, make-up 20.6 dB) that brings quiet digital voice, loud squelch tails and tone bursts to one level.
- **EQ**: six bands, **Band 1** to **Band 6**, each with **On**, a **Type**, a **Frequency** (20 to 20,000 Hz), a **Gain** (−24 to +24 dB) and a **Q** (0.1 to 10).
  - A **Bell** lifts or cuts around its frequency: **Gain** says how much, **Q** how narrow (a higher Q touches fewer neighbouring frequencies).
  - A **Low shelf** or **High shelf** lifts or cuts everything below or above its frequency by the **Gain**.
  - A **Low cut** or **High cut** takes out everything below or above its frequency, 12 dB an octave; it has no Gain.
  - The curve above shows what the bands that are on do together, each marked with its number in its colour. Changes are heard at once and glide, so nothing clicks.
- **Compressor**: it turns loud passages down so they sit nearer the quiet ones, then turns the whole up again.
  - **One knob** sets everything from one **Amount**, 0 to 100%. At 0% it changes nothing ("No compression"); further up it starts turning down sooner and harder, up to 6:1 above −35 dB at 100%. The line under the knob says what the setting stands for: at 50%, "3.5:1 above -22 dB, make-up 8.0 dB".
  - **Full controls** sets each part on its own: **Threshold** (−60 to 0 dB: sound above it is turned down), **Ratio** (1:1 to 30:1: how hard; 4:1 lets 1 dB through for every 4 dB over the threshold), **Attack** (how quickly it turns down, 0.1 to 100 ms), **Release** (how quickly it lets back up, 20 ms to 2 s) and **Make-up** (0 to 40 dB of gain after it).
- **Reduction** shows how far the compressor is turning the radio selected down at this moment, from 0 to 30 dB. It shows "—" when that radio's EQ button is off or the compressor is left out.
- The switch beside **EQ** and **COMPRESSOR** leaves either one out while the other works.
- The compressor works on the radio's whole sound, after the Multi Monitor channels are put together, with one gain for left and right, so each channel stays in its place between the speakers. The volume comes after it, so the volume knob works as before and the compressor's threshold stays where it was set. Between transmissions it lets go, as a studio compressor does, so a loud squelch tail does not leave the next quiet call turned down.
- It works on every mode, broadcast FM too.

## Tone squelch (TSQL)

Many users can share one frequency, each sending a tone or code under the speech to say whose transmission it is: a CTCSS tone ("PL", such as 136.5 Hz), a DCS code ("DPL", such as 125) or, on P25, a NAC (such as 293). TSQL lets you hear only the ones you want.

- In the channel editor, tick **Tone filter** for each channel you want filtered. Its **Tone / code** field says what to listen for, as RadioReference writes it: "136.5 PL", "125 DPL", "293 NAC". The line under the box says what the filter will do; a tone it cannot read (CSQ, a DMR color code) filters nothing.
- With **TSQL** on, a channel whose tone filter is ticked is heard only while its signal carries that tone, code or NAC. Anything else on the frequency is ignored: not heard, and a scan does not stop for it. Every channel without the tone filter is heard as before.
- With **TSQL** off, everything is heard, whatever it carries.
- Where several stored channels share a frequency, the frequency is filtered only if every one of them has its tone filter ticked; then a signal with any of their tones is heard. If one of them is not filtered, the frequency is heard whatever it carries.
- With TSQL on the display shows the tone or code it hears on an analog signal ("PL 136.5", "DCS 023"); a P25 signal shows its NAC as always. On a shared frequency the name of the channel that sends that tone is shown.
- It takes about half a second to recognise a tone, so the first moment of each transmission on a filtered channel is not heard. A scan that stops on a filtered channel waits up to 0.6 s for its tone; without it the scan moves on and passes that channel by for 5 seconds.
- Each radio has its own TSQL button. It does nothing in trunk mode, which chooses calls by talkgroup.

## Blocked bands

The cellular telephone bands (824 to 849 and 869 to 894 MHz) are blocked: they cannot be received, and frequencies in them are left out of imports.

# Channels and groups

A stored channel is a frequency with a name and what is known about it. Channels live in groups, and a channel can be in as many groups as you like.

## Three kinds of group

- **User groups**: the ones you make, in the channel editor or by naming a group when importing.
- **Auto groups by location**: made by the program, one for each location in use (a town, a county, statewide, nationwide).
- **Auto groups by tag**: made by the program, one for each tag in use (Fire Dispatch, Law Tac, Aircraft…).

## The Groups tab

- Tick one or several groups to show and scan. With none ticked, nothing is. **All** ticks every one; **None** unticks every one, to start again from a few.
- The user groups, the location groups and the tag groups each have a column. The number beside a group is how many stored channels it holds.
- **In the scan**, at the right, lists the frequencies of the ticked groups, each with a tick. Untick one to leave it out of the scan. With several radios the list and its ticks are those of the radio selected: the other radios keep theirs. The ticks on Channels are the same ones. A change takes effect at once, also on a running scan.
- Click a frequency in **In the scan** to end the scan and tune to it; the frequency the radio is on is lit. The **▲** and **▼** arrows beside the heading tune to the ticked frequency above or below in the list, going round at the ends.
- The filter box shows only the groups and frequencies whose names hold what is typed. It changes no ticks.
- With one radio, the line under Scan on the deck says which groups are ticked and how many frequencies are to be scanned; clicking it opens this tab.

## The Channels tab

- The stored channels of the ticked groups, as a table: Scan tick (the selected radio's own, as on Groups), frequency, name, mode, groups and place, tag. Choosing one tunes to it.
- **Store** keeps the frequency on the display under the name typed. With one group ticked it goes in that group; otherwise in "My channels", or where it already was.
- **Delete** removes the selected channel.

## The channel editor

**Channel editor**, at the right end of the tab row, opens the channel editor in a window of its own.

- **Filter**: type any words from the name, agency, description, tag, tone, callsign or frequency. **Group**, under it, shows one group only, or the channels in no group.
- Click a column heading to sort; drag a heading's edge to change its width. In a window too narrow for every column, the widest are drawn narrower until it is made wider again; the widths you chose are kept.
- Select a channel to edit its fields at the right. **Receive as** sets the mode and filter used for that channel. A change to it, to the frequency or to the tone filter takes effect at once, also on a running scan.
- The **Scan** tick here is for every radio. A dash in the box means the radios differ, each having ticks of its own on the main window's Groups and Channels tabs; a click there unticks it for every radio, and another ticks it for every radio.
- **Tone filter**, under the tone field, makes that channel heard only with its tone, code or NAC while **TSQL** is on. The tick beside each tone in the list does the same.
- Select several (Shift or Command click, Shift or Ctrl click on Windows and Linux) to tick or untick them for scanning or their tone filter, delete them, or put them in a group. **Add to group** makes the group if it is new.
- Double-click a channel to tune the radio to it.
- **Groups ▾** is the groups editor: every group you made, with how many channels are in it. Pick one to show its channels, rename it or delete it. **New group** makes an empty group, which stays until you delete it; to fill it, select channels and tick it at the right. Deleting a group leaves its channels stored.
- **Duplicates** lists the channels stored more than once, set by set. Choose what counts as the same channel; **Select the extras** selects all but the fullest of each set, ready for Delete. Nothing is deleted until you press Delete.

## Export and import

**Export…** in the channel editor writes everything you have stored to one file (JSON): every channel with all its fields, its groups, Scan tick and tone filter; the groups you made by name, empty ones too; and the stored trunked systems with their sites, frequencies and talkgroups, ticks included. Use it as a backup, or to take your channels to another computer. Settings, the scan ticks that are one radio's own, the RadioReference sign-in and what was fetched from RadioReference are not in it.

**Import…** takes such a file (or RadioReference CSV downloads; it tells them apart). It shows what the file holds and asks what to do with it:

- **Add to stored** adds the file's channels, groups and trunked systems to yours. A channel you already have (the same imported row, or the same frequency, name and description) is kept as it is, with your edits, and joins the groups it is in in the file. A trunked system you already have is left as it is. Into an empty list every channel goes in as it is.
- **Replace stored** makes your channels and groups the file's; each trunked system in the file replaces yours, with the file's ticks, and a system not in the file is removed. What was stored before is first written to a file named "Before import" and the date, in the SimpleScanner folder (see **Files and privacy**), so it can be imported back.
- **Leave out** passes the file by.

> Export and import with the same version of SimpleScanner. A file from another version is still read, and the editor says so in a warning, but anything one version has and the other has not (a field added since) is left out or left empty. A file written by a newer version in a layout this one does not know is refused: update first.

## What is not used yet

A DMR color code in the tone field is shown on the display but is not used to decide what is heard. PL tones, DCS codes and P25 NACs are, with the tone filter and **TSQL** (see **Tone squelch (TSQL)**).

# Scanning and searching

## Scan

**Scan** visits the ticked channels of the ticked groups. It looks at several megahertz at a time, so channels that are close together are checked at once.

- The scan stops on a channel while there is a signal above the squelch mark, and for two seconds after.
- **Skip** leaves the channel the scan has stopped on and carries on.
- **Avoid** leaves it and keeps it out of the scan for the time set in **Avoid for** on Settings (30 minutes, 1 hour, or the full session). Closing the app clears every avoid.
- **Resume after** (Settings) is the longest the scan stays on a busy channel before it carries on, from 15 seconds to 10 minutes, or **Hold** to stay until the signal drops. A channel left this way is passed by for ten seconds so the others get a turn.

## Multi Monitor

With **Multi** on, a scan that finds several active channels in the stretch of band it is looking at plays up to four of them at once, each from its own place between the speakers. Each radio has its own **Multi** button, beside its Scan button; it works for a search as well.

- **The stretch of band.** The radio watches about 6.4 MHz from one tuning. Only channels inside that stretch can be heard together; the scan moves to the next stretch when the one it is on has gone quiet.
- **Four rows.** While the radio scans in this mode, its display gives way to four rows, one for each place: **33% L**, **33% R**, **Hard L** and **Hard R**. Each row shows the channel it holds, its details, its level, and a lamp: **RX** lit while the signal is heard, **WAIT** outlined while the channel is kept for a reply.
- **Places.** A signal heard alone plays in the centre. When a second one starts, each glides to its own place, and back to the centre when it is alone again.
- **Hang time.** After a signal drops, its row keeps the channel for the **Multi hang time** set on Settings (2 to 15 seconds, 8 to begin with), so that the reply is heard on the same row. The one hang time applies to every radio.
- **Resume after.** In this mode the Resume after time limits the whole stay in one stretch of band, not each channel. For long conversations set it long, or to **Hold**.
- **One signal, one row.** A strong signal also shows up on the channels right beside it. Such a channel is not given a row of its own, and a much weaker signal on the next channel waits until the stronger one stops.
- **Skip and Avoid.** Each row has its own **Skip** and **Avoid** for the channel it holds; the others carry on. The main **Skip** leaves the whole stretch of band and passes by every channel held in it for a while. The main **Avoid** is not used in this mode.
- **Pan.** A radio's **Pan** on the Radio tab is applied on top of the places: off centre it squeezes all four towards one side. Keep it in the middle for the full spread.
- Digital voice is decoded on each row, so up to four digital calls can be heard at once. Linked repeaters often carry the same call: two rows, or two radios, may then play the same voice.

## Search

The **Search** tab looks through a range of frequencies for anything above the squelch mark.

- Type the lowest and the highest frequency in MHz and press the search button.
- **Quick ranges** fill in a range with one click. The app starts with seven: Airband 118–137, 2 m 144–148, VHF high 148–174, Marine 156–162, NOAA 162.40–162.55, 70 cm 420–450 and UHF 450–470 (all in MHz).
- **Edit…** beside them opens the **Quick ranges** window, a list with a name and the two frequencies of each range. Change any of them by typing in it.
  - **Add** makes a new range from what is in the From and To boxes of the Search tab, named after them (such as "144–148"); give it a better name if you like. With those boxes empty it starts blank.
  - **▲** and **▼** move a range up or down: the buttons on the Search tab follow the same order. **✕** deletes it.
  - Frequencies are in MHz, from 0.1 to 2000, and the first must be lower than the second. A comma works as the decimal point too.
  - A range with something wrong says what under it ("Give it a name", "The second frequency must be above the first" and so on), and **Save** stays grey until it is put right.
  - **Restore defaults** puts back the seven the app came with, in place of the list.
  - Nothing changes until **Save**. **Cancel** leaves the list as it was.
- You may delete every range: the Search tab then says so and offers **Edit…** to add one.
- It uses the band's usual channel spacing unless a Step is chosen in Tune.
- **Skip** leaves a frequency out for ten minutes. **Store** keeps the one it has stopped on: it opens Channels with the name box ready.

## Signal Hunter: what a search finds, and the hunt

With **Log what it finds** ticked on the Search tab (it is ticked to begin with), every frequency a search stops on that is not among your stored channels or trunked systems goes in a log of its own, with what was heard there: how often and for how long, how strong, the CTCSS tone, DCS code or P25 NAC, and the digital format (with DMR's colour code or NXDN's RAN). While it searches, tones and codes are decoded whether or not TSQL is on.

- A stored frequency heard with a tone, code or NAC that none of the channels on it has is logged too, marked **New tone/NAC**: the stored tone may be out of date, or someone else shares the frequency.
- **Found…** opens the log; it reads **Found (3 new)…** when there are new frequencies to look at. It is beside **Log what it finds** and in the Signal Hunter card.
- The log is a list, one frequency a line: **MHz**, **Mode**, **Tone/code**, **Digital** (the format; "control" for a P25 control channel, "enc" when encrypted), **Times** heard, **Heard for** (all together), **Peak dB**, **Last heard** and **Notes** (your note, what RadioReference says, and marks such as **New tone/NAC**, **Saved**, **Ignored** or **Steady carrier**). Click a column's heading to sort by it.
- **Show** picks which part of the log is listed: **New** (to begin with), **New and saved**, **New tones/NACs on stored channels**, **Saved**, **Ignored** or **Everything**. The filter box narrows it further by frequency, mode, tone or code, format or note. The line at the right counts what is shown, what is new and what is in the log.
- Click a line to pick it; Shift-click or Ctrl-click (⌘-click on a Mac) picks several. The buttons work on all those picked.
- **Tune** (or a double-click) puts the radio selected in the main window on the frequency, in the mode it was heard in.
- **Ignore** keeps a frequency in the log, so it is not offered as new again, but out of the list. **Back to new** puts ignored or saved frequencies back among the new ones. **Delete** takes it out of the log altogether; heard again, it comes back as new.
- **Note**: with one frequency picked, type your own words on it ("Who it might be") and press **Keep note**.
- **Save to group**: choose a group from the list, or type a new name (it starts as "Found"), and press **Save**. The frequencies picked are added to your stored channels in that group, each with its mode, the tone or code heard most, and "Found by the Signal Hunter" and the date as its description; a note becomes the channel's name. A frequency already stored joins the group instead of being stored twice. They are then marked **Saved** in the log. Nothing else of the log goes into your channels.
- The log is kept in its own file, hunter.db, beside the app's settings.

### What RadioReference says

**Fill in from RadioReference…**, in the log window, fetches the conventional frequencies of your county from RadioReference into the hunter's own file, so that the log can say whose a frequency heard may be. Your stored channels are not touched.

- It uses the account of the RadioReference window: sign in there once with **Remember user name and password** ticked, and choose your state and county (or look up your ZIP code). That county is the home county, and is always ticked.
- The window lists your state's counties, with **Find a county** to find one by name. Tick any neighbouring counties to fetch as well; each line says how many frequencies are kept for it and when they were fetched.
- **Fetch** fetches the counties ticked, with a bar showing how far it has got; it turns into **Stop** while it runs. A county takes one request for each of its lists and for each agency listed in it; statewide and nationwide agencies are left out.
- **At most [200] requests** stops a fetch there (10 to 5000), to go easy on RadioReference. What was fetched in the last week costs nothing, so **Fetch** again carries on where it stopped.
- **Forget** takes the ticked counties' frequencies out of the hunter's file again.
- Each frequency of the log with an entry there shows it in its Notes ("RR: Manchester: Police Dispatch · 136.5 PL · FMN"). With one frequency picked, the **RadioReference** list under the log gives every entry on it, likeliest first: the one with the tone or code heard, then one of the digital format heard, then the home county's.
- With **Save with its details** ticked, a frequency saved to a group takes RadioReference's entry (the one chosen, or the likeliest when several frequencies are saved): its name, agency, tone, format and location, as the RadioReference window would load it. A frequency already among your channels from RadioReference joins the group instead of being stored twice.
- A frequency RadioReference has nothing on: **Look it up** opens your county's page on radioreference.com with the frequency on the clipboard, to find there or in its wiki.

### The hunt

**Hunt**, in the Signal Hunter card under the search, goes through the quick ranges ticked under **Hunt in** (several at once; with none ticked, the From–To range above) looking for what is on the air, not to listen to it:

- It is silent, and holds one frequency at a time: Multi Monitor rests while the radio hunts and is back afterwards.
- On a signal it stays only as long as it takes to tell what it is: about a quarter of a second more once a tone, code, NAC or digital identity is heard; up to a second and a bit for an analogue signal to show a tone; up to two seconds for a digital one to give its NAC, colour code or RAN; three seconds at most. A signal that drops is left after under half a second.
- Then it moves on, and passes that frequency by for half a minute, so that it covers its ranges instead of sitting on one busy channel.
- Of neighbouring channels that hear one strong signal, only the strongest is taken.
- Your stored frequencies with no tone or code stored are not stopped on: nothing heard there would be new. Stored frequencies with a tone or code are, so that a new tone is found.
- A carrier that is there the whole stop with nothing on it (no sound, tone or code) is passed by for five minutes. Heard that way three times and never otherwise, it is marked **Steady carrier** in the log and later hunts leave it out, as they do what you ignore. Such carriers are often made by the radio itself ("birdies") or by equipment nearby.
- Each radio hunts on its own: one can hunt while another scans or listens. The radio's display shows how fast it is going and how many signals it has found ("Hunting · 12 passes/s · 5 signals"), and the last one found.
- When it starts, the radio's status line says how many channels it will look at and how many it passes by (stored without a tone, ignored, or steady carriers). "Everything in these ranges is stored or passed by" means there is nothing left in those ranges it could find new.
- **Stop hunt**, tuning the radio, or starting a scan ends the hunt.

> P25 Phase 2 (TDMA) cannot be told on a frequency nothing is known about: such a signal is logged as heard, without a digital format. Very short transmissions can be missed between two passes of the search.

# Trunk mode

A trunked radio system shares a few frequencies among many talkgroups. One frequency of each site, its control channel, says all the time which talkgroup has been given which voice frequency. In trunk mode a radio listens to the control channel, goes to the voice frequency of each call you want to hear, and comes back after it.

## What it follows

- P25 trunked systems whose sites have an FDMA (Phase 1) control channel, as nearly all P25 sites do. Simulcast sites (several transmitters on one frequency) are received too.
- Phase 1 voice calls, from ordinary (C4FM) and simulcast transmitters.
- Phase 2 voice calls (TDMA: two calls share a frequency, each in its own time slot). The radio goes to the call's frequency and plays its slot.
- Phase 2 speech uses the AMBE+2 codec. A build made without it shows Phase 2 calls and logs them as "no voice codec", silent.

## What it does not follow

- Sites whose control channel is TDMA (a Phase 2 control channel). The RadioReference window marks such a site "TDMA control"; trunk mode keeps looking for a control channel it cannot read.
- Encrypted calls: they are logged and not followed.
- Calls from one radio to another (unit to unit): logged as not ticked.
- Patches and regroups (talkgroups joined for a while) are not understood as such: a call is followed under the talkgroup it is granted to, if that one is wanted.
- Trunked systems that are not P25: DMR Tier III, Motorola Type II (SmartNet, SmartZone), EDACS, NXDN trunking and the others.

## Loading a system

- Open **Channel editor**, then **RadioReference online…**, and sign in (it needs a Premium account; see **RadioReference**).
- Choose the place. Under **Trunked systems**, tick the P25 system and press **Load**: its sites, their frequencies and its talkgroups are stored.
- Talkgroups whose traffic RadioReference marks as all encrypted come unticked; the rest come ticked.

## Starting it

- On the **Trunk** tab choose the system, and the site whose control channel is heard best where you are. Press **Trunk**. The **Trunk** button on the Scan card (with one radio) does the same (with no site chosen yet it opens the tab), as do the **Trunk** buttons in each radio's strip and in the small window.
- Choosing another site while in trunk mode moves there at once.
- Trunk mode and a scan exclude each other: starting one stops the other. Tuning by hand or choosing a mode also ends it.
- Each radio has its own system and site. Two radios can be in trunk mode at once, on two systems, two sites, or the same one; the talkgroup ticks belong to the system, so radios on the same system share them. Selecting the other radio (**Controls for**) leaves trunk mode running on the first.
- In trunk mode the mode shows narrow FM, which trunk mode uses.
- **Skip** leaves the call being followed. **Avoid** is not used: untick the talkgroup instead, or use **Hold**.

## Several calls at once (Multi)

With **Multi** on, trunk mode follows up to four calls at once, as Multi Monitor does for a scan.

- **Four rows.** The display gives way to four rows, one for each place between the speakers (**33% L**, **33% R**, **Hard L**, **Hard R**). Each row shows a call: its voice frequency, the talkgroup's name and description, the talkgroup and the radio talking, its level, and **RX** while it is on or **WAIT** while its reply is waited for. A call heard alone plays in the centre.
- **A conversation keeps its row.** After a transmission ends its row is kept for the **Multi hang time** (Settings), and the reply, granted on whatever voice frequency, comes back to the same row and place. A row waiting for a reply is let go at once if its voice frequency is given to another talkgroup.
- **All four taken.** A new call takes the row that has waited longest for a reply. With four calls on the air at once a fifth is logged as **busy**.
- **The 6.4 MHz the radio watches.** Calls on voice frequencies inside it, with the control channel, are followed together. One outside it is followed only when no other call is held (the radio must leave the control channel to reach it), and otherwise logged as **busy**.
- **Skip** on a row leaves that call; the main **Skip** leaves them all. A row's **Avoid** is not used.
- Each call takes a share of the computer's time, a Phase 2 call a little more; switching **Multi** off goes back to one call at a time without stopping trunk mode.
- A radio in trunk mode when the app closes, or when its power button stops it, starts in trunk mode again on the same site, if that site is still stored.

## The Trunk tab

- **The status line**: what trunk mode is doing (looking for the control channel, on it, following a call, waiting for a reply), then the control frequency, what the site says of itself (NAC, WACN and system in hex, RFSS and site), and the control channel's messages a second. Its tip lists the neighbouring sites the control channel names. **Not the site chosen** appears when the control channel heard is another site's or system's.
- **Talkgroups**, under their categories. Each has a tick, and each category has one that ticks or unticks all of it. The filter, **All** and **None** work on the talkgroups shown. The ticks belong to the system, so every radio on it shares them, and a change takes effect at once.
- **Play talkgroups not in the list**: follow calls to talkgroups RadioReference does not list, shown as "TG" and their number. The same for every radio.
- **Hold**: follow only the talkgroup of the call being followed (or of the last one) until Hold is pressed again. The ticks are left as they are.
- **Recent calls**: every call the control channel granted, newest first, with the time, the talkgroup, the radio calling, the voice frequency, how long it was heard, and what became of it. Emergency calls are in the warning colour. The tip of a row says more, among it the time slot of a Phase 2 call.

What became of a call:

- **heard**: followed, and speech was played. **skipped**: left with Skip.
- **busy**: another call was being followed at the time.
- **not ticked**: its talkgroup is not ticked, or it was a call to one radio.
- **encrypted**: the control channel or the call itself said it is encrypted. It is not followed, or it is left.
- **lost**: followed, but no speech came (a weak or distant voice frequency, or the call ended at once).
- **no voice codec**: a Phase 2 call followed and shown, silent, in a build without the AMBE+2 codec.

## Good to know

- A conversation is one call. Each transmission of it is granted again, often on another frequency, and the radio follows it there. A voice that drops out for a moment on a weak signal does not end the call while the control channel still says it is on.
- The radio watches about 6.4 MHz from one tuning. It is placed to hold the control channel and as many of the site's voice frequencies as fit. A call outside that stretch is reached by retuning to it and back (its row's tip says so); the control channel is not heard meanwhile.

# Digital voice

Digital voice is recognised by itself on any narrow FM channel. Nothing has to be set, and what is written in a channel's Signal type field does not matter.

- **P25 Phase 1** (conventional, and the calls of trunked systems in trunk mode): speech, with the NAC, talkgroup and radio ID.
- **P25 Phase 2** (TDMA, two calls to a frequency): in trunk mode only, where the control channel says which time slot a call is on (see **Trunk mode**).
- **DMR** (Tier II conventional: repeaters, and mobiles heard directly): speech, with the color code, time slot, talkgroup, radio ID and talker alias. It follows one of the two time slots at a time: the first with a call.
- **NXDN** (conventional, 4800 and 9600 bit/s): speech, with the RAN, talkgroup and radio ID. Calls in NXDN's full-rate voice mode are shown, not decoded.
- **D-STAR**: speech, with the callsigns and the transmission's short text message.
- **C4FM (Yaesu System Fusion)**: speech in DN, VW and the other voice and data mode, with the callsigns and the digital group ID.

## What it does not do

- Trunked systems are followed in trunk mode only, and only P25 ones (see **Trunk mode**). Scanning a trunked system's frequencies as channels plays nothing useful, so a CSV download stores them unticked.
- Encrypted calls are shown and stay silent.
- DMR, NXDN, P25 Phase 2 and System Fusion DN speech uses the AMBE+2 codec. A build made without it still follows these signals and shows who is talking; the display then says "no voice codec" and the call is silent.

# RadioReference

RadioReference (radioreference.com) keeps a database of who uses which frequency. SimpleScanner can take frequencies from it in two ways, both reached from the **Channel editor**:

- **Import…** reads a CSV file you downloaded from the website yourself.
- **RadioReference online…** asks RadioReference's web service directly and lets you browse by place.

Both end the same way: stored channels in a group you name, which you can then edit, regroup and scan. They can be mixed, and a channel is not stored twice.

## CSV import

This is the simple way, and the one to use if you have no Premium subscription to hand or no connection where you are.

- Sign in at radioreference.com in your web browser, go to the frequency page of a county or an agency, and download it as CSV. RadioReference offers the download to its Premium subscribers.
- In the channel editor press **Import…** and choose the file. Several files can be chosen at once.
- For each file the editor shows what it found and asks for a group name. A county or town name is the usual choice. Press **Import**, or **Leave out** to pass the file by.

What to know about it:

- SimpleScanner itself needs no account and no connection for this. A file someone gave you works as well.
- The file must be a frequency download: it needs a "Frequency Output" column. A talkgroup download of a trunked system is refused.
- It reads the frequency, repeater input, alpha tag (which becomes the name), agency or category, description, tag, mode, tone, FCC callsign and station class.
- Importing the same file again adds nothing twice. A channel already stored is kept as it is, with your edits, and joins the group named.
- Frequencies of a trunked system's sites (tag TRS) are stored but not ticked for scanning.
- A CSV file does not say where a channel is used, so its channels have no location, and no location group, unless that place has also been fetched online or you type the location in the editor.

## RadioReference online

The browser is a window of its own: sign in, choose a place, tick what you want, load it.

It needs your own RadioReference account with a Premium subscription: RadioReference's web service answers Premium subscribers only. (It also needs SimpleScanner's own application key, which tells RadioReference which program is asking. It is built into the packages on the GitHub Releases page, so there is nothing to enter.)

Using it:

- Type your user name and password and press **Sign in**. With **Remember user name and password** ticked (as it is to begin with), they are kept, and you are signed in by yourself whenever the window opens, after every restart. Untick it before signing in to keep neither. **Sign out** forgets the password.
- If RadioReference says the user name or password is not recognised but they work on the website, press **Show** in the password box to see what was really typed. A keyboard set to another layout (a Raspberry Pi starts with a UK one) puts different symbols on some keys, such as `@`, `"` and `#`. Use your RadioReference user name, not your email address. The password is hidden again once you are signed in.
- Choose a place: type a United States ZIP code and press **Find**, or choose a country, a state or province, and a county. With a ZIP code, each list shows its distance from it.
- The tree at the left shows what the place has: categories, agencies, and the frequency lists under them. Click a list (a line with no arrow) to see its frequencies at the right.
- Tick the lists you want, check the group name beside **Load** (it starts as the county's name), and press **Load**.

What to know about it:

- What is fetched is kept on this computer for a week, so browsing a place again is quick and does not ask RadioReference again. **Fetch again** asks afresh. After signing out, what was fetched before can still be browsed.
- Each channel gets a location (the town where RadioReference lists a county by town, otherwise the county, "statewide" or "nationwide"), so the location groups fill by themselves.
- Channels already stored are not added twice, including ones that came from a CSV file of the same place.
- Telemetry (data) channels are stored but not ticked for scanning.
- Trunked systems are listed under **Trunked systems**. A P25 system has a tick box: ticked, **Load** stores it whole (its sites, their frequencies and its talkgroups) for trunk mode, with no group name needed. Loading it again brings it up to date and keeps your talkgroup ticks. Systems of other kinds are dimmed, with no tick box.
- Where RadioReference marks a channel as encrypted, its signal type ends in "e" (some of the traffic) or "E" (all of it).

## The difference in short

- **What you need.** CSV: only the file. Online: a Premium account and a connection.
- **How you choose.** CSV: whatever is in the file, one county or agency at a time. Online: browse the tree and tick exactly the categories and agencies wanted, with a preview of each.
- **Location groups.** CSV: none by itself. Online: every channel gets its location.
- **Trunked systems.** CSV: site frequencies are stored unticked, as channels. Online: a P25 system is loaded whole for trunk mode.
- **Telemetry.** CSV: stored like any other channel. Online: stored unticked.
- **Keeping up to date.** CSV: download and import the file again. Online: Fetch again, then Load; only what is new is added.

In both, a channel you have edited is never overwritten by a later import.

# Several radios

With more than one RSP plugged in, the scanner can run them together.

## Choosing receivers at start

- The app starts with a list of the receivers it can see. Tick the ones to use and press the **Use** button. Only those are run and shown; one left unticked is not in the window, and stays free for another program.
- The receivers used last time are already ticked.
- **Search again** looks once more, after plugging a receiver in or closing the program that had it. Under the list the app says if SDRplay's software is not answering.
- With no receiver found, **Open without a receiver** opens the app all the same, to work on the channels.
- **Use these next time without asking** skips the list from then on, as long as one of those receivers is plugged in. To have the list back, switch on **Ask at start** on the **Radio** tab.
- To use other receivers, close the app and start it again.
- Started with `--start` (switch the receivers on at launch), the app does not ask.
- With one radio running, choosing another plugged-in radio in the **Receiver** box shows that it is not running here. **Change over to this radio now** stops the one in use and runs the chosen one in its place at once, with the settings on screen; its groups and scan ticks are its own, if it has been used before.

## How it works

- Each radio has a strip at the top of the window: power, frequency, channel, mode, level, and its own Scan, Multi, Trunk, Skip and Avoid buttons.
- Click a strip, or the radio's name after **Controls for** above the deck, to select that radio; its strip is outlined. The Tune and Audio cards and the Groups, Channels, Search, Trunk and Radio tabs work the radio selected. There is no Scan card: each strip has its own Scan, Multi, Trunk, Skip and Avoid. Selecting another radio leaves what the others are doing (a scan, trunk mode) running. A click on the frequency of a radio that is not selected only selects it; once it is selected, its digits tune by wheel or click as the big display's do.
- Each radio has its own ticked groups and its own **In the scan** ticks. Those shown are the selected radio's, and the Groups tab says whose they are.
- A strip's **Scan** starts and stops that radio and leaves the others as they are: one can sit on a fixed channel while another scans, or follows a trunked system (see **Trunk mode**).
- Each radio scans the channels ticked for it in its own groups, whatever the other radios scan. The stored channels are common to all: give two radios the same groups and both scan them; give each its own and they divide the work as you choose.
- A Scan tick changed on Groups or Channels is for the selected radio only. One changed in the channel editor is for every radio.
- Each radio keeps its own settings (antenna, gain, squelch, volume and the rest) under its serial number. **Pan** on the Radio tab puts a radio's sound to the left or the right, to tell them apart by ear.
- Each radio runs in a helper process of its own, started and ended by the program: the SDRplay software gives a program one radio, and any radio that stops working is restarted in a fresh helper (see **Troubleshooting**).

## USB: each radio needs room on the bus

> Running several radios depends on a USB bus with enough bandwidth to carry them all. Every RSP is a USB 2.0 device and sends the scanner a wide slice of spectrum without a pause: about 7.7 million samples a second, a large share of what one USB 2.0 connection (480 Mbit/s) can carry. Two radios that share one such connection will not both fit.

- Plug each radio into its own port on the computer, not into a shared hub.
- A USB 3 hub does not help: USB 2.0 devices on it still share the hub's single USB 2.0 link to the computer.
- Keyboards, audio interfaces, cameras and disks on the same hub take their share too.
- Signs of a bus that is too full: breaks or stutter in the sound, a radio that will not start or stops by itself, a scan that slows down, or trouble that appears only when the second radio is switched on.
- An RTL-SDR dongle sends less (2.4 million samples a second), and an RSPdx and a dongle have run side by side with nothing lost, each on a USB connection of its own.
- If it happens, move one radio to another port (on a desktop, one at the front and one at the back are often on separate controllers), or put it on a Thunderbolt dock, which has a USB controller of its own.

# Listening from another device

SimpleScanner can serve each radio's sound on your network, with what it is receiving, so you can listen on a phone, a tablet or another computer while the scanner runs. It is off until you switch it on.

## Switching it on

- On the **Settings** tab, in the **Listen from another device** card, set **Stream server** to **On**. The card then lists the addresses to open, such as `http://192.168.1.20:8090/`: type one into the browser of a phone or computer on the same network. **Open the page** opens it on this computer.
- **Port**: the TCP port it is served on, 8090 unless another program uses it. A port that is taken is said under the settings; choose another.
- **Password**: asked for by the page and by players, with any user name. It is kept where your system keeps passwords (see **Files and privacy**). With no password, other web sites still cannot work the scanner through a browser: the server only answers to this computer's own addresses, refuses requests whose Origin is another site, and the page sends a fresh per-run token with its buttons. But anyone who can reach the port on your network can open the page and control the scanner, so set a password if others share your network.
- **Quality**: the stream's bitrate, joint stereo at 22 kHz: 16, 24, 32 (to begin with), 48 or 64 kbps. **32 kbps** is clear speech and about 14 MB an hour for each listener; **16 kbps** uses half that, and is what Broadcastify feeds use. Higher is no clearer for radio speech. Joint stereo keeps Multi Monitor's left/right seats and stereo FM separated; Broadcastify and Icecast feeds remain mono.
- A changed port or password takes effect a moment after you stop typing.
- The line under the card says how it is doing: on which port, with a password or not, and how many are listening; or, in amber, what is wrong (a port in use by another program, a password that could not be read, and so on).
- While it runs, **Open the page** opens it in this computer's browser.
- On macOS the first time, the system may ask whether SimpleScanner may accept incoming network connections: allow it, or nothing can connect.

## The page

The web page works on both desktop and phone browsers (with a sticky bottom navigation bar on narrow screens). Switching between views keeps the audio streams playing, with a stop chip in the top bar for each radio you are listening to.

- **Displays**: an LCD display card for each radio, showing the single-channel readout (channel, agency, frequency, mode, digital or tone details, squelch mark and signal level) or all four **Multi Monitor** seats (**33% L**, **33% R**, **Hard L** and **Hard R**) with each seat's **Skip** and **Avoid** buttons. Under each display: **Listen** (**Stop** to stop; **Retry** if the sound broke off), a volume slider for that device only, **Scan** (**Stop** while it scans, searches or hunts), **Multi**, **Trunk**, **Skip**, **Avoid** and a **Heard** button that jumps straight to that radio's call history. When the scanner cannot do what was asked, a line under the buttons says why for a few seconds. Skip and Avoid are grey when there is nothing to leave; Avoid is not used on the main row in Multi Monitor (each seat has its own) or in trunk mode.
- **Last Heard**: a separate filterable page for each radio showing up to 250 calls heard lately (including concurrent Multi Monitor calls with their seat, digital or tone details, duration and encrypted mark), with a **Tune** button on each row.
- **Scan & Settings**: choose a radio (when more than one is running) and switch between three sub-tabs:
  - **Scan Frequencies**: tick or untick individual scan frequencies for that radio, filter by text or by All / Enabled / Disabled, or press **Tune**. Changes are saved and taken up by a running scan at once, without touching the other radios or changing what the desktop window has selected.
  - **Groups**: tick **User Groups**, **Location** and **Tag** groups for that radio (or press **All** / **None**). Changing groups stops that radio's current scan.
  - **Parameters**: direct tune in MHz, step arrows and step size, mode (**Auto**, **AM**, **NFM**, **WFM**), **Squelch**, **Auto SQ**, **TSQL**, **EQ**, receiver **Power** (with confirmation before turning off), the shared scan timing (**Avoid for**, **Resume after**, **Multi hang**), and the `/listen.m3u` playlist link. Channel editing, RadioReference imports, EQ curves and stream server settings remain on the desktop app.
- Anyone who can open the page can listen and control the scanner (including tuning and scan lists): set a **Password** if others share your network. The page's buttons send an explicit desired state (such as scan on/off or power on/off), so a repeated request cannot toggle the same control back; a slow action is reported as still working rather than failed.
- The text on the **Displays** page changes as the sound it describes is heard: it is held back by as much as the browser has buffered, a few seconds. The buttons follow the scanner at once.
- If the scanner stops answering (closed, or the network went), a line at the top says so and the page keeps trying.
- A phone's browser may stop playing when its screen locks. A player app (such as VLC) keeps going.
- Up to 20 players can listen at once, over all the radios together. A player that stops taking the sound for ten seconds is let go.

## In a player

- Each radio is a stream of its own: `/radio1`, `/radio2` and so on after the address, such as `http://192.168.1.20:8090/radio1`. `/listen.m3u` is a playlist of all of them.
- Players that show a stream's title (VLC, foobar2000, most internet-radio apps) show what the display says, updated as it changes.
- With a password, give it in the address: `http://any:password@192.168.1.20:8090/radio1`.

## What is streamed

- Each radio's sound after its EQ and compressor (when they are on for it) and before its volume: the volume, Mute and Pan on this computer do not change the stream. A squelched channel is silence, and so is a hunt (see **The hunt**).
- Every radio is streamed while the server is on, whether it is running or not (silence while it is off), so a player stays connected through a restart.
- With Multi Monitor, the built-in stream server sends joint stereo at 22 kHz so each seat keeps its left/right place (and broadcast FM keeps its stereo). External Icecast and Broadcastify feeds remain mono.

## From outside your network

The server listens on this computer's network addresses only. To listen from elsewhere, set up port forwarding on your router or a VPN yourself, and set a password: it is plain HTTP, not encrypted. Or send the radio to a server out there: see **Sending to a server**.

# Sending to a server

A feed sends one radio to an Icecast server, or to your Broadcastify feed, for anyone to listen to from anywhere. Each radio can have more than one feed (Broadcastify and your own Icecast, say), and the feeds work whether the stream server above is on or off.

## Setting up a feed

- On the **Settings** tab, under **Send to a server**, press **Add a feed**. It is added for the radio selected, and starts off; fill it in, then set **Feed** to **On**. With several feeds, pick one in the list to see and change its settings.
- **Server kind**: **Icecast** for any Icecast server (your own, or a mount someone gave you); **Broadcastify** for a Broadcastify feed.
- **Radio**: the radio it sends.
- **Server** and **Mount**: where it goes. For Broadcastify, copy the **Server**, **Mount** and **Password** from your feed's technical details on Broadcastify (on the feed's owner page). An address pasted in whole, such as `http://audio9.example.com/` or `example.org:8000`, is taken apart. The mount starts as `/scanner`; a `/` is put in front if you leave it out.
- **Port** and **User name** (Icecast only): Icecast's own port is 8000, and its source user name is `source` unless the server's owner gave another.
- **Password**: the source password for the mount. It is kept where your system keeps passwords (see **Files and privacy**).
- **Quality** (Icecast only): the bitrate, mono at 22 kHz. A Broadcastify feed is always 16 kbps mono at 22,050 Hz, the format Broadcastify asks for.
- **Titles** ("Send what the display says as the stream's title", ticked to begin with): send what the display says (channel · agency · frequency, or talkgroup · system) as the stream's title, by Icecast's metadata call, when it changes and at most every few seconds. Listeners whose player shows titles see it.

## While it runs

- The list shows each feed with a green dot while it is on air, and what it is doing: on air since when and how much it has sent, or why it is not.
- A feed keeps sending while it is on, silence and all, so the server sees it up even when the radio is quiet or switched off. It stops only when you switch it off, remove it, or close SimpleScanner.
- After a failure (the network went, the server restarted) it connects again by itself, waiting 2 seconds, then longer each time up to a minute. A password the server refuses is said, and tried again a minute later.
- **Remove** stops the feed picked in the list and forgets it and its password.

## Broadcastify

A Broadcastify feed must be applied for and approved by Broadcastify before it can be sent; its terms are theirs. SimpleScanner sends it as Broadcastify asks (MP3, 16 kbps, mono, 22,050 Hz) to the server and mount Broadcastify gave you, on port 80. Sending to Broadcastify itself has not been tried: it was made and tested against an Icecast server, which is what Broadcastify's feeds are.

# Settings

## The Radio tab

The settings of one radio: the one chosen in the **Receiver** box, which is the one selected when it is running.

- **Receiver**: the radio these settings belong to, when more than one is plugged in. Choosing one that is running selects it. An RSP another program is using is not listed; a dongle is, but will not start. For one plugged in but not running, see **Change over to this radio now** under **Several radios**.
- **Use at start**: this radio is one to use: ticked already in the list at start, or used without asking when **Ask at start** is off (see **Several radios**). Takes effect at the next start.
- **Ask at start**: show the list of receivers at each start. For the whole app, not one radio.
- **RSP driver**: what works the RSP receivers, all of them; a change here takes effect when the app is next started. The list of receivers at start has the same choice, and there it takes effect at once. **SDRplay API** is SDRplay's own software, installed separately. **simplersp** is an optimized driver that comes with the app and needs nothing installed on a Mac. Until you choose, simplersp is used on a Mac and on Linux, and the SDRplay API on Windows. It has been tried on an RSPdx and an RSP1 on a Mac. The level bar can read differently with each, so check **Squelch** after changing. On Windows simplersp needs the WinUSB driver for the RSP, set with Zadig as for a dongle (see **RTL-SDR dongles** under **Hardware**), and the SDRplay API cannot use the RSP while it has that driver; this has not been tried. On Linux, plug the RSP in again after installing the package.
- **Antenna**: the antenna socket, on models with more than one that the app can switch (see **Hardware**). The list appears once the radio has started.
- An RTL-SDR dongle has controls of its own here: see **RTL-SDR dongles** under **Hardware**. Those below are an RSP's, except **Receiver**, **Use at start**, **Ask at start**, **RSP driver**, **Correction** and **Pan**, which every radio has.
- **Gain (LNA step)**: front-end attenuation; 0 is the most gain. With Auto gain on, this is the most gain the scanner may use. The number of steps depends on the model and the band: a band with fewer steps uses its highest one, and the step set here comes back on bands that have it, so a scan through such a band does not lower it. Each radio keeps its own step.
- **Auto gain**: the scanner steps the radio's front-end attenuation up on overload and back down when it clears.
- **Correction**: frequency correction in parts per million, a tenth at a time with − and + (whole parts on a dongle). Leave at 0 unless signals on known frequencies all read off by the same proportion.
- **MW/FM notch**: switches in the radio's notch filters for the AM (medium wave, about 0.5 to 1.7 MHz) and FM (88 to 108 MHz) broadcast bands, so strong broadcast stations cannot overload it while it listens elsewhere. One switch covers both bands. Turn it off to listen to AM or FM broadcast stations.
- **HDR mode** (RSPdx and RSPdx-R2 with the simplersp driver; shown once the radio has started): below 2 MHz the antenna goes past the tuner, straight to the converter, which copes better with strong AM broadcast and longwave stations. It is on unless you switch it off, and changes nothing above 2 MHz. While it is in use, **HDR** shows before the LNA step under the display. The LNA step then has 22 positions, 0 to 21. Levels read higher than without it (13 to 19 dB on the RSPdx it was tried on), so check **Squelch** after switching it or tuning across 2 MHz. Either makes a short gap in the sound. Turn the **MW/FM notch** off to listen to AM broadcast.
- **HDR width**: how much HDR mode receives round the frequency: 200 kHz, 500 kHz, 1.2 MHz or 1.7 MHz. At 1.2 or 1.7 MHz the whole AM broadcast band is scanned without retuning; a narrower one takes more steps. For longwave a narrow one is better: with 200 kHz up to 400 kHz, or 500 kHz up to 250 kHz, the radio uses a filter that keeps the AM broadcast band out.
- **Bias-T**: puts DC (about 4.7 V) on the antenna socket to power a masthead preamplifier or an active antenna. On an RSPdx it is on Antenna B only, on an RSPduo on Tuner 2 only. Leave it off unless something on that socket needs the power.
- **Pan**: where this radio's sound sits between the left and right speaker.

## The Settings tab

For the whole app.

- **Output**: which sound device the audio goes to. It can be changed while receiving. **Refresh** looks again after one is plugged in.
- **Appearance**: **System** follows the system's Light or Dark appearance, and changes with it; **Light** or **Dark** keeps to one.
- **Display in Light**: in the Light appearance the display **Stays dark**, like a scanner's LCD, or **Follows** it, dark amber on cream.
- **Interface size**: draws the whole main window smaller or larger, from 80% to 125%. **Auto** is 100% on a screen with room for the window, and 90% or 80% on a smaller one (such as a 1024 × 600 touch screen). Smaller fits more on a small screen; larger is easier to touch.
- **Avoid for** and **Resume after**: see **Scanning and searching**. **Multi hang time**: see **Multi Monitor** under **Scanning and searching**.
- **Listen from another device**: the stream server; see **Listening from another device**.
- **Send to a server**: feeds to Icecast and Broadcastify; see **Sending to a server**.

## The Sound tab

The EQ and compressor, the same for every radio; see **EQ and compressor** under **Tuning and listening**.

# Hardware

SimpleScanner works SDRplay RSP receivers, through SDRplay's API version 3 or the simplersp driver that comes with it, and RTL-SDR dongles, through librtlsdr. Either kind works alone, and they can run side by side (see **Several radios**). It does not work other makes of SDR (Airspy, HackRF and so on).

## The RSP models

- **RSPdx** and **RSPdx-R2**: the models the app was written for. Antenna A, B and C can be chosen; bias T (on Antenna B) and the MW/FM broadcast notch are supported. With the simplersp driver they use HDR mode below 2 MHz (see **The Radio tab** under **Settings**). HDR mode has been tried on an RSPdx, not on an RSPdx-R2.
- **RSP1A** and **RSP1B**: one antenna socket; bias T and the MW/FM broadcast notch are supported.
- **RSP1**: one antenna socket. It has no bias T and no notch filter.
- **RSP2** and **RSP2pro**: received on Antenna A; the app does not switch to Antenna B or the Hi-Z port. Bias T is on Antenna B, so it is of no use here; the MW/FM broadcast notch is supported.
- **RSPduo**: used as one receiver, with its three inputs (see **The RSPduo** below).

## The RSPduo

- It runs as one receiver (its single-tuner mode), with the same coverage per scan step as the other models. The two tuners cannot be run as two receivers at once. Close any other program that uses the RSPduo first.
- **Antenna** offers its three inputs. **Tuner 1 50 Ω** and **Tuner 2 50 Ω** are the two SMA sockets, for every band.
- **Tuner 1 Hi-Z** is the high-impedance input, for long wire antennas on HF and medium wave, below 60 MHz. Use a 50 Ω input for VHF and UHF. On Hi-Z the gain has steps 0 to 4.
- Moving between Tuner 1's two inputs is immediate. Moving to or from Tuner 2 switches the radio off and on again on the other tuner, which takes a second or two.
- Bias T is on Tuner 2 only; it is not switched on while Tuner 1 is in use. The MW/FM broadcast notch works on every input (on Hi-Z it is the MW notch).
- The RSPduo support follows SDRplay's API specification and has not yet been tried on a real RSPduo. If something does not work, SimpleScanner.log (in `~/Library/Logs` on macOS, in the settings folder on Windows and Linux) says what the radio offered, what it was asked for and what it refused; please send it with a report.

## RTL-SDR dongles

A dongle plugged into this computer is listed in the **Receiver** box beside any RSP, and scans, searches, hunts and follows trunked systems as an RSP does. The SDRplay API is not needed for it.

**What to expect beside an RSP**

- It watches about 2 MHz from one tuning, where an RSP watches about 6.4 MHz, and takes longer to retune. A scan or search over a wide range is slower: measured on a Mac, with an R820T tuner, at a little over half an RSPdx's speed. On Linux it is slower still, as the system's librtlsdr takes longer to retune. Give it channels that lie close together, and it keeps up well.
- Its samples are coarser (8 bits), so strong local signals hide weak ones sooner.
- Trunk mode suits sites whose control and voice channels lie within about 2 MHz. A call outside that takes the dongle off the control channel until it ends. **Multi** likewise plays only channels inside the 2 MHz.

**Setting it up**

- **Mac**: nothing to install.
- **Windows**: the dongle needs the WinUSB driver, which SimpleScanner cannot install for it. Without any driver the dongle is not listed at all; with the television one Windows may give it, it does not start. Run Zadig (zadig.akeo.ie), choose **Options > List All Devices**, pick the dongle (often "Bulk-In, Interface (Interface 0)"), and install **WinUSB**, not libusb-win32 or libusbK. Take care to pick the dongle: the driver of whatever is picked is replaced. Then unplug the dongle, plug it in again and start SimpleScanner.
- **Linux**: the package installs librtlsdr with it. If the dongle is listed as `rtl0`, or the app says that there is no USB permission, unplug it and plug it in again, so that the permissions that came with librtlsdr apply. If the app says that another program has it and none does, the kernel's television driver may have it: `sudo modprobe -r dvb_usb_rtl28xxu` frees it until the next start of the computer.
- **RTL-SDR Blog V4**: needs librtlsdr 2.0.2 or later. The Mac and Windows packages have it; Debian 12 and the Raspberry Pi OS made from it have an older one, which works with other dongles.

**Its controls on the Radio tab**

- **Gain mode**: **Scanner auto** (the usual) sets the gain for each stretch of band by itself. **Manual** keeps the gain you set. **Tuner AGC** leaves it to the tuner chip.
- **Gain**: in dB, more to the right. On Manual it is the gain; on Scanner auto it is the most the scanner may use.
- **RTL AGC**: a second gain loop in the dongle's converter. Leave it off for scanning. With it or the Tuner AGC on, the gain is not known, so levels, the squelch and the scan cannot be trusted; the tab says so.
- **Sample rate**: 2.4 MS/s is the usual. A lower one watches less at a time and loads the USB less; the top one may lose samples. A change starts the dongle again.
- **Tuner filter**: **Automatic** follows the sample rate. A narrower one helps against strong stations close by.
- **HF reception**: how it listens below 24 MHz, where most tuners stop. **Automatic** goes past the tuner there (direct sampling, on the Q input), unless the dongle has an upconverter of its own. This works well only on a dongle made or changed for HF.
- **Offset tuning**: shown only for the tuners that take it.
- **Bias-T**: puts DC on the antenna socket, to power a preamplifier there. Only dongles with the parts for it can (RTL-SDR Blog's V3 and V4, for example); on others the switch does nothing. The app cannot tell which yours is. It is off until you switch it on, is kept for that dongle alone, and goes off when the radio is switched off. Leave it off unless something on that socket needs the power: DC can harm an antenna or a device not made for it.

**Two dongles** are told apart by serial number, and many are sold with the same one (00000001). Give one another number with `rtl_eeprom -s` (from the rtl-sdr tools), unplug it and plug it in again.

## What has been tried

An RSPdx alone, an RSPdx with an RSP1, and an RSPdx with an RTL-SDR dongle (a Nooelec NESDR SMArt v5, with the R820T tuner) are what the app has been run with, on a Mac. Dongles with other tuners should work, but have not been tried. The other RSP models are opened the same way through the same API and should stream, but have not been tried. Reports are welcome.

## Limits that apply to every radio

- Coverage in the app is 0.1 to 2000 MHz, less the blocked cellular bands. An RTL-SDR dongle reaches 1766 MHz; above that it gives silence.
- A radio can be held by one program at a time. Close other SDR programs before starting, and wait a few seconds after closing one.
- With **RSP driver** set to SDRplay API, the computer needs that API installed and its service running. If the app says the API is not installed or its service is not answering, install it from sdrplay.com/api, or restart the service or the computer.
- Several radios at once need USB bandwidth for each (see **Several radios**).

## Antennas

A scanner is only as good as its antenna. A discone or a wideband scanner antenna outdoors and clear of the building does far more than any setting in the app. If strong broadcast stations nearby cause OVERLOAD, switch on the MW/FM broadcast notch and leave Auto gain on.

# Troubleshooting

- **"No SDRplay radio found"**: check the cable, and that no other program (or another copy of SimpleScanner) has the radio.
- **An RTL-SDR dongle is not listed**: check the cable, and on Windows that it has the WinUSB driver (see **RTL-SDR dongles** under **Hardware**).
- **An RTL-SDR dongle stops by itself**: the message says why. `SimpleScanner.log` has more, to send in with a report: on Windows in `%LOCALAPPDATA%\SimpleScanner`, on a Mac in `~/Library/Logs`.
- **An RTL-SDR dongle is listed but does not start**: usually another program has it. On Windows it may lack the WinUSB driver (see **RTL-SDR dongles** under **Hardware**). On Linux it may be the USB permission: unplug it and plug it in again.
- **"No radio found"**: neither an RSP nor a dongle answered. Check the cable, and close other radio programs.
- **"The SDRplay API is not installed"** (for an RSP; a dongle does not need it): install it from sdrplay.com/api and start again, or choose simplersp as the **RSP driver**, in the list of receivers at start or on the **Radio** tab.
- **Running but silent**: check Mute, Volume, the Output device on Settings, and that the squelch mark is below the signal. Check the Antenna socket chosen on the Radio tab.
- **The scan never stops, or stops on noise**: the squelch mark is too high, or too low. Set it just above the bar's resting level, or switch on Auto squelch.
- **OVERLOAD shows often**: leave Auto gain on, raise the LNA step, and switch on the MW/FM broadcast notch.
- **There is no HDR mode switch on the Radio tab**: it is there only for an RSPdx or RSPdx-R2, with **RSP driver** set to simplersp, once that radio has been switched on.
- **The squelch stays open, or shut, after crossing 2 MHz or switching HDR mode**: levels read higher in HDR mode. Set the squelch mark again.
- **A digital call is shown but silent**: it is encrypted (ENCRYPTED shows), or it is a kind the app shows without decoding, or this build has no AMBE+2 codec ("no voice codec").
- **Stutter with two radios**: the USB bus is too full. See **Several radios**.
- **A radio stops by itself after a while** (most often an original RSP1, after half an hour or more of scanning): its USB link has jammed, or the SDRplay software reports it unplugged. The app notices within a few seconds, resets the radio's USB connection, and starts it again in a fresh helper with the same settings and the same scan or trunk mode; the sound drops for about fifteen seconds, and the window stays as it was, scanning or trunking, meanwhile. Switch the radio off while this is going on and it stays off. If it stops again within a minute the app gives up and says so: unplug the radio, plug it back in, and switch it on. Each event is written to SimpleScanner.log: in `~/Library/Logs` on macOS, in the settings folder (see **Files and privacy**) on Windows and Linux. The USB reset is done on macOS only; elsewhere the radio is started again without it.
- **Switching a radio on takes half a minute**: the radio was left jammed, and the app is resetting its USB connection before it starts it (macOS). It waits up to 45 seconds; if the radio has not started by then it says so and leaves the radio off.
- **Avoid does nothing**: the radio is not answering at that moment (it may be about to be restarted). Press it again once the scan is running.
- **A feed will not go on air**: the status under its settings says why, and when it will try again.
  - "The server refused the user name or password": check the password (and for Icecast the user name) against what the server's owner or Broadcastify gave.
  - "The server refused the mount": another source may be sending to it already.
  - "The server has no such mount": check the mount's spelling, with its `/`.
  - "The server's name was not found", "Nothing is listening at that port" or "The server could not be reached": check the server's name and port, and this computer's connection.
  - "Radio 2 is not connected": the feed's radio is not running in SimpleScanner; it starts sending once the radio is.
- **Another device cannot open the stream page**: check that it is on the same network, that the address is one the Settings card lists, and that the computer's firewall lets SimpleScanner accept connections (System Settings → Network → Firewall on macOS). A guest Wi-Fi network often keeps its devices apart.
- **The sound pumps, or noise rises between calls, with EQ on**: the compressor is set hard. Lower **Amount**, or with **Full controls** raise **Threshold** or lower **Make-up**. **Hard level 12:1** is meant to be hard; the other presets change the EQ only.
- **Everything sounds thin or muffled with EQ on**: a band is cutting too much. Press **Flat**, then try **Speech clarity**. The **EQ** button on a radio's Audio card switches it all off for that radio to compare.
- **Log what it finds logs nothing**: only frequencies the search stops on are logged, and only those not among your stored channels and trunked systems (or heard with a new tone or NAC). Check the squelch mark is just above the resting level, as for a search.
- **A hunt finds the same useless signal again and again**: if it is a carrier with nothing on it, three hunts mark it **Steady carrier** by themselves. Otherwise pick it in **Found…** and press **Ignore**.
- **The RadioReference browser will not sign in**: it needs a Premium subscription, and a copy of SimpleScanner built with the application key (every package on the Releases page is). The line under the account bar says which is missing.

# Files and privacy

- Settings and the database of stored channels are in a folder called SimpleScanner: `~/Library/Application Support/SimpleScanner` on macOS, `%LOCALAPPDATA%\SimpleScanner` on Windows, `~/.local/share/SimpleScanner` on Linux. The database (simplescanner.db) also holds what was fetched from RadioReference. Uninstalling the app leaves the folder.
- The Signal Hunter's log, and the county frequencies fetched for it from RadioReference, are in hunter.db in the same folder, apart from your channels. Deleting that file (with the app closed) empties the log and the fetched county frequencies, and touches nothing else.
- With **Remember user name and password** ticked, the RadioReference user name is kept in the settings and the password where your system keeps passwords: the login keychain on macOS, the Credential Manager on Windows. On Linux it is in the file radioreference.login in the same folder, readable only by you and not encrypted. **Sign out** removes it.
- The stream server's password is kept the same way (in the file stream.login on Linux), and so is each feed's (in a file feed-….login for each on Linux; **Remove** forgets it). The server is off unless you switch it on; while it is on, anyone on your network can listen and control the scanner from the page, unless a password is set.
- To move your channels to another computer, use **Export…** and **Import…** in the channel editor (see **Export and import**), with the same version of SimpleScanner on both. Or close the app and copy that folder.
- The app talks to the network for RadioReference online and the hunter's **Fill in from RadioReference…**, only when you use them (**Look it up** opens radioreference.com in your browser), and once at each start to ask GitHub which SimpleScanner release is the latest. That asks for the release's number and nothing else is sent; nothing is downloaded or installed. With the stream server on it also answers devices on your network that connect to it, and each feed that is on connects to its server and sends to it.

# About

**Help › About SimpleScanner** (on macOS, **SimpleScanner › About SimpleScanner**) shows the version, who made it, the licence and the credits.

## Updates

At each start the app asks GitHub which release is the latest. When a newer one is out, "Version … is available" appears at the right of the tab headings: click it to open the release's page, where the packages are, or click ✕ to hide it until the version after. **Check for updates** in About, or **Help › Check for Updates…**, asks again at any time and says what it found. The app never downloads or installs anything itself; install the new version as you did the first, and your settings and channels are kept.

## Licence and credits

Copyright (C) 2026 KC2RGW Chris. SimpleScanner is free software under the GNU General Public License, version 3 or any later version (GPL-3.0-or-later). It comes with no warranty. The source is at github.com/kingsqueak/SimpleScanner.

It builds on miniaudio (audio output), RadioFoundry and DSD (digital voice receivers), mbelib (speech decoders), LAME (the MP3 encoder for the streams), and librtlsdr with libusb (RTL-SDR dongles), each under its own licence, and on Avalonia for the window. Their notices are in THIRD-PARTY-NOTICES.txt, which comes with the app.

The AMBE and AMBE+2 speech decoders may be covered by patents in some countries: see the README.

SDRplay and RSP are SDRplay's names; RadioReference is RadioReference.com's. SimpleScanner is not connected with either.
