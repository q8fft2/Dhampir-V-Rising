<p align="center"><img src="media/banner.jpg" alt="Dhampir" width="100%"></p>

<h3 align="center">D walks the roads of Vardoran.</h3>

<p align="center"><b>English</b> · <a href="README.ar.md">العربية</a> · <a href="README.ja.md">日本語</a></p>

<p align="center">
<a href="https://github.com/q8fft2/Dhampir-V-Rising/releases"><img src="https://img.shields.io/badge/Download-1.0.0-1f6feb?style=for-the-badge" alt="Download 1.0.0"></a>
<a href="https://athbistudio.pages.dev"><img src="https://img.shields.io/badge/AthbiStudio-website-30363d?style=for-the-badge" alt="AthbiStudio"></a>
<a href="https://www.youtube.com/@AthbiStudio"><img src="https://img.shields.io/badge/YouTube-30363d?style=for-the-badge&logo=youtube&logoColor=white" alt="YouTube"></a>
<a href="https://x.com/AthbiStudio"><img src="https://img.shields.io/badge/X-30363d?style=for-the-badge&logo=x&logoColor=white" alt="X"></a>
</p>

From dusk until morning a hunter in black walks the old roads. He does not come for you. Let him pass and nothing happens; draw on him and you will learn why no house sent him. He speaks rarely. His left hand speaks a little more.

**Dhampir** is a free, unofficial fan mod for V Rising, by [AthbiStudio](https://athbistudio.pages.dev).

## Trailer

<p align="center"><a href="https://github.com/q8fft2/Dhampir-V-Rising/raw/main/media/trailer.mp4"><img src="media/trailer.webp" alt="The trailer" width="100%"></a><br><sub>Recorded in the game itself. This picture is silent: click it to download the video with sound (10 MB).</sub></p>

## What waits on the road

- **A boss with a life of his own.** Level 95. He walks the roads at night, stays off land that vampires have claimed, and is gone by day.
- **He looks before he fights.** You are never forced to face him. If you do, the fight has three phases, and none of them is gentle.
- **A left hand that talks.** 101 short conversations about what you do near him, and many meetings without a single word.
- **A figure from another world.** A hand-drawn look inside the game's own engine, with his own way of moving and fighting.
- **His own place on the V Blood page.** You can track him by the game's own rules.
- **Your world stays yours.** Nothing of him is written into your save, so it opens without the mod as well.
- **He can be beaten.** There is no reward for it but the memory.

## Pictures

<table>
<tr>
<td width="50%" valign="top"><img src="media/road.jpg" alt="He comes down the road. Somebody has decided to be a toad."><br><sub>He comes down the road. Somebody has decided to be a toad.</sub></td>
<td width="50%" valign="top"><img src="media/play.jpg" alt="The same moment, as you play it."><br><sub>The same moment, as you play it.</sub></td>
</tr>
<tr>
<td width="50%" valign="top"><img src="media/left-hand.jpg" alt="The one who does most of the talking."><br><sub>The one who does most of the talking.</sub></td>
<td width="50%" valign="top"><img src="media/fight.jpg" alt="Whoever draws on him gets an answer."><br><sub>Whoever draws on him gets an answer.</sub></td>
</tr>
<tr>
<td width="50%" valign="top"><img src="media/castle.jpg" alt="A castle, its lord, and a passer-by."><br><sub>A castle, its lord, and a passer-by.</sub></td>
<td width="50%" valign="top"><img src="media/vblood.jpg" alt="On the V Blood page, beside Dracula."><br><sub>On the V Blood page, beside Dracula.</sub></td>
</tr>
</table>

## Languages

| | Arabic | English | Japanese |
|---|:---:|:---:|:---:|
| Subtitles and texts | ✓ | ✓ | ✓ |
| Voices | | | ✓ |

The mod follows the language of your game. You can choose another, or no subtitles at all, in **Options → General**, at the end of the list. It changes at once, and only for you: every player on a server chooses for themselves.

## Install

You need **V Rising 1.1 for Windows** (tested on 1.1.13) and [BepInExPack V Rising 1.733.2](https://thunderstore.io/c/v-rising/p/BepInEx/BepInExPack_V_Rising/), with the button "Manual Download".

### Single player, or a world you host from the game's menu

1. Close the game and open its folder: in Steam, right-click V Rising → Manage → Browse local files.
2. Open the BepInExPack archive. Copy everything inside its folder `BepInExPack_V_Rising` into the game's folder, **and once more** into the folder `VRising_Server` inside it.
3. Download `Dhampir-1.0.0.zip` from [Releases](https://github.com/q8fft2/Dhampir-V-Rising/releases), and copy its two folders into the game's folder.
4. Start the game and leave it open. The first start takes five to ten minutes, and the window may look frozen meanwhile: the files for the game and for private worlds are being made. Later starts are as short as ever.

### Playing with friends

Every player installs the mod in the same way, in the same version. Whoever only joins the worlds of others can leave out everything that goes into `VRising_Server`.

### A dedicated or rented server

1. Stop the server.
2. Copy the contents of `BepInExPack_V_Rising` beside `VRisingServer.exe`.
3. Copy the `BepInEx` folder that is inside this archive's `VRising_Server` to the same place.
4. Start the server. The first start takes some minutes longer.

A rented server must allow BepInEx and your own files. Official servers cannot have the mod.

> [!NOTE]
> **Playing together is experimental.** The mod is made for it, but so far it has been tested with one player only: in a private world, and on a separate Windows server. Several players at once, rented servers and Linux hosts have not been tested yet. If you try it, [tell us how it went](https://github.com/q8fft2/Dhampir-V-Rising/issues).

## Update

After an update of the game, the long first start happens once more. For a new version of the mod, delete the two `Dhampir` folders named below and install the new ones.

## Remove

Delete these two folders, and your worlds open without him:

- `BepInEx/plugins/Dhampir`
- `VRising_Server/BepInEx/plugins/Dhampir`

Two small files in `BepInEx/config`, whose names begin with `com.athbistudio.dhampir`, hold the chosen language and what the left hand remembers. You can delete them too. BepInEx itself is a separate program, and other mods may need it.

## Questions

**Where is he?** On the roads, between dusk and morning. When your gear is close enough to his level, choose *Track Blood* on his V Blood page.

**He is not in my private world.** Private worlds run in `VRising_Server`. Check that both BepInExPack and the mod are in there too.

**The game looks frozen.** On the first start that is normal for five to ten minutes. Leave it open.

**Something is wrong.** Open an [issue](https://github.com/q8fft2/Dhampir-V-Rising/issues) and say what you did and what happened. If you add `BepInEx/LogOutput.log`, remove anything personal from it first.

## Support

The mod is free, and nothing in it is held back. If you would like to support AthbiStudio's projects, you can do so [through PayPal](https://www.paypal.com/donate/?hosted_button_id=AYC6ELCVTAYY4).

## Rights

Dhampir © 2026 AthbiStudio, all rights reserved; see [LICENSE](LICENSE.txt) and [CREDITS](CREDITS.txt). You may install it and show it in videos and streams. Please link to this page instead of uploading the files again. The source code is not published.

V Rising belongs to Stunlock Studios, and Vampire Hunter D to its owners. Neither has endorsed this mod.

<p align="center"><a href="https://athbistudio.pages.dev">athbistudio.pages.dev</a> · <a href="https://www.youtube.com/@AthbiStudio">YouTube</a> · <a href="https://x.com/AthbiStudio">X</a></p>
