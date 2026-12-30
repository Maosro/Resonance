# Resonance

A live wallpaper for Windows 10/11 that reacts to whatever your PC is playing. It sits behind your icons.

## Set up

1. Download this repository and run `build.cmd`. It makes `Resonance.exe` with the compiler built into Windows; nothing else is needed.
2. Optional, for timing songs by listening: put the CPU build of [whisper.cpp](https://github.com/ggml-org/whisper.cpp/releases) at `speech\program\Release\whisper-cli.exe`, and `ggml-large-v3-turbo-q5_0.bin` from [its models](https://huggingface.co/ggerganov/whisper.cpp) in `speech`. Everything else works without them.

Run `Resonance.exe`. To open its menu, press **Ctrl+Alt+R**, run `Resonance.exe` again, or click its icon by the clock (it may be behind the ^ arrow).
To turn the wallpaper off or on again quickly, press **Ctrl+Alt+Q**, or choose *Turn off* in the menu. Your normal desktop comes back and nothing is drawn or listened to until you turn it on.
The Resonance icon on the desktop does the same, and starts the program if it is not running (it is a shortcut to `Resonance.exe --switch`).
If another program uses the menu shortcut, the first free one of Ctrl+Alt+M, W or V is used instead; `resonance.log` says which.

## Scenes

| Scene | What it is | Mouse | Click on the desktop |
|---|---|---|---|
| Halo | Album cover in a ring of light, with drifting smoke | The ring bends toward you | Ripple |
| Ink | Real liquid simulation stirred by the music | Drag through the liquid | Drops ink |
| Horizon | Mountains made from the last two seconds of sound; the sun wears the album cover | Look around, lift the ground | Shockwave |
| Orb | Liquid metal that swells with the bass | It leans toward you, dust parts | Wave through the dust |

## Lyrics, queue and icons

- **Lyrics** appear in time with the song, on the second monitor. They come from lrclib.net; not every song has them. When a site copy has a time for each word, that is used; otherwise the words are spread over the line. If they run early or late, change *Lyrics > Timing*. Change the font under *Lettering*.
- **YouTube and other players** work too. Extras such as "(Official Video)" are removed and "Artist - Song" titles are split before the lyrics are looked up. A video with an intro can still run out of time, and only Spotify songs are timed by listening.
- **Songs without timed lyrics** are timed by your own PC. Play one in Spotify from start to end; a minute or two later its lyrics are saved in the `lyrics` folder and show the next time it plays. When the words are on lrclib.net only the timing is worked out, otherwise the words are written down by ear and some will be wrong. Files in `lyrics` can be edited, or deleted to try again. Switch it off with *Lyrics > Listen to songs with missing or weak timing*. Songs whose timing on the site is weak (a single copy, or no time for each word) are listened to as well; the site's timing stays when the result is not clear enough.
- **Queue circle** shows the current song and the ones you just heard. To show what is coming up, choose *Queue circle > Show upcoming songs from Spotify* and follow the steps. Click an upcoming song to skip to it. Drag the dot on the ring to move through the song. Your sign-in is kept in `spotify.dat`, encrypted for your Windows account.
- **Desktop icons** appear when the mouse comes into the left quarter of the main monitor, and leave as soon as it moves right past the last icon there. They fade in and out, and come back when you quit.
- **Player buttons** (previous, play or pause, next) are at the bottom left of the second monitor and light up as the mouse comes near. Beside them is the PC's volume: drag the slider, or click the speaker to mute.
- Each of these can be moved or switched off in the menu.

## Good to know

- It hears your default output device. Music sent to a phone or speaker with Spotify Connect makes no sound on the PC, so nothing moves.
- Song title and cover come from Windows' own media controls. For songs with missing or weak lyric timing, only Spotify's own sound is kept while the song plays; it is deleted once the lyrics are timed and never leaves the PC. While a game is open the timing waits, and up to 30 songs are kept until it has ended; closing Resonance deletes them. No other sound is recorded. With lyrics on, the song's title, artist, album and length are sent to lrclib.net.
- A monitor stops drawing while windows cover it completely.
- **Light mode**, in the menu, is for weaker PCs: scenes are drawn at half size and enlarged, at no more than 30 frames a second. Lyrics, the queue and the buttons stay sharp.
- Settings are in `settings.ini`; problems are written to `resonance.log`.

## Make your own scene

Copy a file in `scenes`, rename it and edit it. It appears in the menu, and saved changes show up live.
`common.glsl` lists what you can use: `uBass`, `uMid`, `uTreble`, `uBeat`, `spec(x)`, `uMouse`, `uClicks`, `pal(t)` and more.

To change the program itself, edit `src` and run `build.cmd` (quit Resonance first). It uses the compiler built into Windows.
