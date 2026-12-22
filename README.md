# Lantern

A small Windows helper for Dead by Daylight. It does two things:

- **Callout maps.** Reads the map name when a match starts and shows the matching callout picture (the "clock") in a corner. It goes away when you are back in the menu. All 58 maps from [hens333.com/callouts](https://hens333.com/callouts/), each in classic and dark.
- **Chat translation.** Watches a box you draw around the chat and shows new messages in your language. Uses a free Gemini key. No AI model runs on your PC.

## Install

1. Get `Lantern-Setup-x.y.z.exe` from **Releases**. The source code is on the same page.
2. Run it. It needs no administrator rights. It is not signed, so Windows may warn you: More info > Run anyway.
3. Set the game to borderless or windowed, otherwise nothing can sit on top of it.
4. On the **Maps** page, press **Download all clocks**. This is needed once.
5. For translation, make a free key at [aistudio.google.com/apikey](https://aistudio.google.com/apikey), paste it on the **Chat** page, then press **Mark chat area** while the chat is visible.

| Shortcut | Does |
|---|---|
| Ctrl+Alt+M | show or hide the map |
| Ctrl+Alt+T | show or hide the translations |

## Is it safe?

**For your PC.** Lantern installs for your user only, doesn't start with Windows, and never updates itself. It can reach three addresses and nothing else: Google (Gemini), Anthropic (Claude) and hens333.com. The Safety page lists every connection it makes. Your key is encrypted by Windows.

**For your account.** Lantern never opens the game's process, reads its memory, changes its files, or reads or sends any input. It copies parts of the visible screen, like a screenshot, and draws its own window. The tests check this on the source and on the finished program, and no release is made if they fail.

**What nobody can promise.** Behaviour doesn't publish a list of allowed tools, so no third-party program is 100% ban-proof, this one included. Two things lower the risk further:

- **Own window** on the Maps page puts the picture in a normal window, for example on a second screen. If chat translation is off too, nothing is drawn over the game.
- You can switch off automatic map reading and pick maps by hand. If chat translation is off too, the screen is never read.

**What is sent.** The map name is read on your PC. For translation, a picture of the chat box you marked, including player names, goes to Google or Anthropic when it changes. On Gemini's free plan Google may use what you send to improve its products.

## Gemini or Claude

Gemini is the default because it has a free plan. Claude also works, but needs an API key: a Claude subscription can't be used by other apps directly. Max, Ultra and Team plans include monthly API credits you can claim under Settings > Billing on claude.ai.

## Build it yourself

With the .NET 10 SDK:

```
dotnet test tests/Lantern.Tests
dotnet publish src/Lantern -c Release -o publish
```

The setup is made from `installer/lantern.iss` with Inno Setup. To publish a new version, raise `Version` in `Directory.Build.props` and push to the default branch.

`src/Lantern.Core` holds everything that can be tested without Windows. `src/Lantern` is the window, the overlays and the screen reading. Every direct call into Windows is in `src/Lantern/Native.cs`.

## Credits

Callout pictures by Lethia and diesermerlin, via hens333.com. They belong to their makers and are not stored here; Lantern downloads them to your PC. The idea comes from Fog Scout and Fog Translate by senisinx. Lantern is written from scratch and contains none of their code.

Not connected to Behaviour Interactive. Dead by Daylight is their trademark. Other notices: [THIRD-PARTY.md](THIRD-PARTY.md).
