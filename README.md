# Lantern

A small Windows helper for Dead by Daylight. It does six things:

- **Callout maps.** Reads the map name when a match starts and shows the matching callout picture (the "clock") in a corner. It goes away when you are back in the lobby or the main menu. All maps from [hens333.com/callouts](https://hens333.com/callouts/) (58 in December 2026), each in classic, dark, and dark without numbers. New maps are picked up from there once a day, or with **Check for new maps**.
- **Lobby.** Up to 4 friends see the same map. One person creates the lobby and sends the invite code; whoever finds or clicks the map first sets it for everyone.
- **Chat translation.** Watches a box you draw around the chat and shows new messages in your language. Uses a free Gemini key. No AI model runs on your PC.
- **1v1 clocks.** Two clocks and a score at the top of the game, off until you switch them on. You start and stop them with a key; nothing is read from the game for it. In a lobby, both players can share them.
- **Timers.** Up to 12 countdowns you start with a key, with a list of perks to pick from, also off until you switch them on.
- **Overlays for streams and matches.** Streaks, scores, tournaments, a countdown, wheels, a crosshair: 15 of them in 25 themes. All off until you switch them on.
- **Servers.** Pick the regions you want to play in; the game cannot reach the others. Shows the ping, the queue times and the server you play on.

You can also find a map by typing a few letters and pressing Enter, and drag the overlay anywhere, resize it, turn it or make it see-through.

> **Status:** Lantern is still a test version. GitHub installs and tries it on a real Windows before each release, with a stand-in window playing the game. It has not yet been tried next to the real game, or with a real translation key.

## Install

1. Get `Lantern-Setup-x.y.z.exe` from **Releases**. The source code is on the same page.
2. Run it. It needs no administrator rights (only the Servers page asks for them, when you use it). It is not signed, so Windows may warn you: More info > Run anyway.
3. Set the game to borderless or windowed, otherwise nothing can sit on top of it.
4. Open Lantern. It downloads all clocks by itself the first time.
5. For translation, make a free key at [aistudio.google.com/apikey](https://aistudio.google.com/apikey), paste it on the **Chat** page, then press **Mark chat area** while the chat is visible.

| Shortcut | Does |
|---|---|
| Ctrl+Alt+M | show or hide the map, also one that waits for the match |
| Ctrl+Alt+F | open the map search |
| Ctrl+Alt+T | turn the chat translation on or off |
| Ctrl+Alt+R | write a reply in another language |
| F1 | 1v1: start or stop the clock |
| F2 | 1v1: the other player |
| F3 | 1v1: clear both clocks |
| F4 | 1v1: undo the last key |
| F5, F6, F7 | start or stop a timer |
| none until you pick one | show the map large, copy a quick phrase |

You can pick other keys on the **Settings** page, and for the 1v1 and the timers on their own pages. Those keys are only taken from the game while the clocks or the timers are switched on. Other programs miss them then, too: a box on the **Settings** page leaves F1 to F11 to whatever program is in front of the game.

## Replying in another language

Ctrl+Alt+R brings Lantern to the front with the cursor in the reply box on the **Home** page. The language is the one of the last message that was translated; you can pick another. Enter translates what you typed and copies it. Lantern also shows what the translation says in your own language, so you can check it. Then click into the game's chat and paste it with Ctrl+V: Lantern never types into the game. It uses the same key as the chat translation, and the shortcut does nothing during a match.

**Quick phrases** below it copy something you write often with one click, in the language that is picked. Each phrase is translated once per language and then kept in the settings. After a reply, **Keep as a quick phrase** adds it to them. Under **Keys for the quick phrases** you can give each one a key that copies it from inside the game; none has one until you do.

## 1v1

Both players run once as survivor, and the longer run wins the round. F1 starts the clock of the first player and stops it, then does the same for the second. The time of the second turns orange in the last half minute before the time to beat, red in the last ten seconds, and green once it is ahead. After that the score counts up by itself, and F1 begins the next round. F2 changes whose turn it is, also to do a run again. F4 takes back the last key: a clock stopped by mistake goes on as if it had never stood still. A wrong score is corrected on the **1v1** page.

A match can go to a number of rounds, like first to 3. The page lists all rounds, and **Copy result** copies them. **Window for streaming** shows the clocks in an ordinary window that OBS can capture.

With three or four players the winner of a round stays, and the next in line takes the place of the other. Lantern keeps the order and everybody's wins. If you share such a 1v1, everybody needs version 0.17.0 or newer.

**Count down 3, 2, 1 with a beep before a clock starts** is off until you tick it. The same key once more cancels it before the clock starts. In a shared 1v1 the others see and hear it, too, a moment later, by as long as the message takes.

**With a friend.** Create a lobby, then press **Share with the lobby** on the 1v1 page. Your friend joins the lobby and presses **Join the 1v1** there. From then on both see the same clocks and both can use their keys; others in the lobby can watch the same way. The PC on which a clock was started measures it, so the same player should also stop it: from the other PC the time is off by as long as the message takes. When both press at the end of a run, the second press within two seconds is ignored.

**Map draw.** The players take turns to ban maps by a click, and **Draw a map** picks one of the rest. In a lobby everybody bans on their own PC, sees the bans of the others at once, and gets the map that is drawn; for that everybody needs version 0.20.0 or newer. Without a lobby one person clicks for everybody. Under **Maps to draw from** you choose which ones are in it; at first it is all maps of normal matches.

## Timers

Countdowns with a name, a time and a key of their own: three to start with, up to 12 if you add some. The list next to **Add this timer** has perks and powers with their seconds, as of December 2026; change them when the game does. At most six are on the screen at a time. The key starts a timer, and stops it when it runs. Lantern does not know what happens in the game: a timer only runs when you start it. If you like, a short sound plays when one runs out.

## Overlays

The **Overlays** page has 15 overlays for streams, streaks and matches:

- **Streaks:** killer streak, survivor streak, all killers, copycat, and a streak as plain text.
- **Matches:** wins and losses, scoreboard, tournament, scrims, broadcast with teams and logos, ladder.
- **More:** event countdown, killer wheel, survivor wheel, crosshair.

Pick one in the list, tick **On the screen**, and drag it to its place. **Lock it** makes clicks go through to the game. You count with the buttons on the page or with keys you pick; there are none until you do. **Undo** takes back the last step.

Each overlay can have one of 25 themes, a colour of your own, and any size. The picture of the killer or survivor goes with it; you can switch it off or pick your own. The pictures are downloaded from deadbydaylight.wiki.gg when an overlay shows them. The 1v1 clocks have eight looks and the timers four.

Everything is drawn by the processor, without the graphics card and without a browser inside. For OBS, add a **Window Capture** and pick the window called "Lantern" with the name of the overlay.

Lantern cannot know what it does not read: world records, the rank on a ladder and the results of a match are typed or counted by you. The crosshair is only drawn on the screen, but nobody outside Behaviour can promise that one is allowed.

## Languages you understand

Under **Languages I understand** on the **Chat** page you tick the other languages you can read. Messages in these are shown as they were written, and no translation comes up over the game.

## Game not in English

Lantern knows the map names and menus only in English. For another language, open **Settings**, pick the language under "Game not in English?" and play a match. The lines Lantern has read then show up there: click the name of the map, say which one it is, and press **Remember**. A map taught once is known with all its layouts (II, III, …). For maps to go away by themselves after a match, also teach the big button at the bottom right of the lobby and of the screen after a match, and two entries of the main menu. **Copy all for a friend** copies what you taught, and a friend with the same language adds it with **Paste words from a friend**; only then is the clipboard read. This was tried with a stand-in window, not yet with the real game.

## Servers

On the **Servers** page you tick the regions you want to play in and press **Apply**. The game then takes the nearest one of those. **Ping and queue times** shows how far away each region is and how long killers and survivors wait there (from [Dead by Queue](https://deadbyqueue.com)), and **Allow all again** puts everything back. Close the game before you change something here.

It works by lines in the hosts file of Windows, which send the names of the other regions nowhere. With **Also block the others in the Windows firewall** (on at first) there are also rules for Dead by Daylight, because the game can otherwise still end up elsewhere now and then. For these Lantern looks for the game in the usual folders of Steam, Epic and Xbox; if it is somewhere else, pick the folder once.

Many matches run through a relay of Amazon since 2026, which hides where the server is. **Also block Amazon's relays in those regions** (on at first) blocks the ones in the regions you did not pick, too. Where they stand is an estimate. If no match starts any more, untick this first.

**Show my server** tells which region you play in, on the page and, if you like, over the game when a match starts. Behind a relay it is an estimate, and Lantern says so. Only an administrator may see which addresses a program talks to, so Windows asks for that. `Lantern.Servers.exe` then runs until you press **Stop** or close Lantern. It sees the addresses and the number of packets, never what is in them, and drops those of other programs.

Windows asks for administrator rights each time, because these two things belong to the administrator. Lantern itself never has them: a small program of its own, `Lantern.Servers.exe`, does this one step and ends (or, for **Show my server**, runs until you stop it). It takes only regions, addresses and programs of the game that it knows. The regions stay blocked while Lantern is closed. Uninstalling Lantern allows them all again.

With few or far regions you may wait longer for a match. It does not work well with a VPN or together with another server blocker; Lantern says so when it finds the lines of one.

## Is it safe?

**For your PC.** Lantern installs for your user only, and starts with Windows only if you switch that on. It can reach only these places: Google (Gemini), Anthropic (Claude), hens333.com for the pictures, ntfy.sh while you are in a lobby, dbd.tricky.lol for the shrine, events and perks once you use those, www.ibemeowing.xyz when you send a bug report, Amazon (ip-ranges.amazonaws.com and dynamodb.*region*.amazonaws.com) when you use the Servers page, api2.deadbyqueue.com for the queue times there, deadbydaylight.wiki.gg for pictures that an overlay or a timer shows, and GitHub for updates. The Safety page lists every connection it makes. Your key is encrypted by Windows.

**For your account.** Lantern never opens the game's process, reads its memory, changes its files, or reads or sends any input. It copies parts of the visible screen, like a screenshot, and draws its own window. The tests check this on the source and on the finished program, and no release is made if they fail.

The Servers page is the one part that changes something outside Lantern: its own lines in the hosts file and its own firewall rules, only after you press the button and Windows has asked you. **Show my server** changes nothing; it uses the packet counting of Windows, not the game.

**What nobody can promise.** Behaviour doesn't publish a list of allowed tools, so no third-party program is 100% ban-proof, this one included. Two things lower the risk further:

- **Own window** on the Maps page puts the picture in a normal window, for example on a second screen. If chat translation, the 1v1 clocks, the timers and the overlays are off too, nothing is drawn over the game.
- You can switch off automatic map reading and pick maps by hand. If chat translation is off too, the screen is never read.

**What is sent.** The map name is read on your PC. For translation, a picture of the chat box you marked, including player names, goes to Google or Anthropic, only the new lines and only when one shows up in it, and only while the bar you type in ("Enter text...") is on the screen: Lantern recognises it by its shape, also just below the marked box, and cuts it off first. Nothing is sent during a match, in the main menu or on other screens. A reply goes there as text, only when you press Enter or **Translate**. The Home page counts the requests of today and shows the last picture (kept in memory only), and the Safety page lists every connection. When the Gemini model you picked is busy, the same picture goes to a second Gemini model with the same key; if you pay for your key, that one can cost more. On Gemini's free plan Google may use what you send to improve its products.

## Old layouts

Layouts with a number, like Coal Tower II, are only in custom games since patch 8.6.0. The Maps page marks them, and **Hide the layouts that are only in custom games** takes them out of the list, the search and the map draw. If the game names one, Lantern still shows it.

## Shrine and events

**Show shrine and events** on the Home page lists the perks in the Shrine of Secrets and the events of this week. It is off at first. While it is on, Lantern asks dbd.tricky.lol, a fan site, about twice a day. Nothing about you or the game is sent.

## Perks

The **Perks** page rolls four random perks for survivor or killer. Untick the perks you do not have, and they are never rolled. In a lobby the others see what you rolled.

For a perk you wait for, tick **Tell me when it is in the shrine**. While Lantern runs it then says so once, with a small message from Windows, and not during a match.

The list of perks comes from dbd.tricky.lol too, when you first ask for it or roll, and at most once a week after that. While you wait for a perk, the shrine is looked up there as described above.

## Settings

**Profiles** on the Home page keep how Lantern is set up under a name: which parts are on, and their place, size and style. One click switches over. Keys, names, the lobby and the marked chat area stay as they are.

On the **Settings** page you can let Lantern start with Windows (also hidden), keep it running as an icon next to the clock when you close the window, change the shortcuts, and choose the folders for the settings and the pictures.

If something does not work, write what went wrong at the bottom of that page and press **Report a problem**. With **Send bug reports** switched on, the report goes through www.ibemeowing.xyz to the maker of Lantern on Discord, and Lantern says whether it arrived. The switch is off at first: then nothing is sent, and the report is only copied. It holds what you typed, the versions of Lantern and Windows, and what you did in Lantern in the last 20 minutes (10 or 5 if that is more than 12 lines or about 900 characters): the buttons, pages, shortcuts and maps you used, with connections that failed and errors. Nothing else you typed, no chat and no pictures are in it. That list is kept in memory only. Lantern takes out keys, links to webhooks, file paths and the names it knows (yours in Windows, those in the lobby and the 1v1). It can't recognise everything, so do not type a password.

For more details, **Copy problem report** below it copies the version, your settings, the last words read from the game and the last errors. It is only copied, never sent, and holds no pictures, keys or invite codes. The words can include names of players, so look at it before you pass it on.

## Updates

When Lantern opens, also from its icon next to the clock, it asks GitHub whether there is a newer release and shows a button if so. Nothing is installed until you press it. The download is compared with the fingerprint GitHub states for the file and only started when it matches. You can switch the check off on the **Updates** page, which also has the changelog.

The fingerprint protects against a damaged or swapped download. It can't protect against someone who takes over this GitHub account, so keep two-factor sign-in on.

## How the lobby works

The Lantern of the person who creates it runs the lobby: it keeps the player list, stops at four, and can remove people.

Players don't connect to each other. Messages go through [ntfy.sh](https://ntfy.sh), a free public relay, so there is no router setup and nobody in the lobby sees your IP address. The relay itself does see it, like any site you visit, but it can't read the messages: they are encrypted with a key made from the invite code. They hold only your lobby name, a random id and the map, the names, times and score of a 1v1 if somebody shares one, the maps and bans of a map draw, and the perks you roll.

Everybody stays in the lobby until they leave it. Closing Lantern only makes you away: it goes back into the lobby when you open it again, and connects to the relay for that. While the host is away the others still share maps and the 1v1 with each other, only nobody new can join. When the host presses **End the lobby for everyone**, it is over. Without a lobby there is no connection to the relay.

Anyone with the code can follow the lobby, so give it only to people you play with. Removing someone takes them off the list; to lock them out for good, create a new lobby.

## Gemini or Claude

Gemini is the default because it has a free plan. Claude also works, but needs an API key: a Claude subscription can't be used by other apps directly. Max, Ultra and Team plans include monthly API credits you can claim under Settings > Billing on claude.ai.

## Build it yourself

On Linux or WSL with the .NET 10 SDK and NSIS (`apt install nsis`), this runs the tests and makes the setup in `dist`:

```
./build.sh
```

To publish a new version, raise `Version` in `Directory.Build.props`, add the same version to the top of `CHANGELOG.md`, and push: GitHub builds the setup, tries it on Windows and adds the release. This needs working GitHub Actions minutes on the account.

`src/Lantern.Core` holds everything that can be tested without Windows. `src/Lantern` is the window, the overlays and the screen reading. `src/Lantern.Servers` is the small program with administrator rights for the Servers page. Every direct call into Windows is in `src/Lantern/Native.cs`, and for the server tracker in `src/Lantern.Servers/Watch.cs`.

## Credits

Callout pictures by Lethia and diesermerlin, via hens333.com. They belong to their makers and are not stored here; Lantern downloads them to your PC. The ideas come from Fog Scout and Fog Translate by senisinx and DBD Map Overlay by LucaFontanot; how the regions can be picked, and the names of their servers, from [Make Your Choice](https://github.com/crweul/make-your-choice) by crweul. Lantern is written from scratch and contains none of their code. The table of where Amazon's relays stand is from [DBD Server Blocker](https://github.com/steaxss/dbd-blocker) by Merwann (MIT License), as is the idea of how to find the server; the queue times are collected by [Dead by Queue](https://deadbyqueue.com). Pictures of killers, survivors and perks come from the [Dead by Daylight Wiki](https://deadbydaylight.wiki.gg) and belong to Behaviour Interactive and the owners of the licensed characters.

Not connected to Behaviour Interactive. Dead by Daylight is their trademark. Other notices: [THIRD-PARTY.md](THIRD-PARTY.md).
