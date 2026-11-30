# nordbuds

Control OnePlus Nord Buds 3 Pro from Windows: noise control, equalizer, BassWave, game mode,
dual connection, tap controls, battery. No phone or HeyMelody needed.

Download `NordBudsTray.exe` and `nordbuds.exe` from the
[latest release](https://github.com/chirag3082/nordbuds/releases/latest), or build them yourself (below).

- `dist\NordBudsTray.exe`: tray icon and flyout. Ctrl+Alt+1 / 2 / 3 = cancelling / off / transparency.
  Right-click the icon for "Start with Windows" and "Quit".
- `dist\nordbuds.exe`: command line. Run it with no arguments for help. It goes through the tray app
  when that is running (about 0.3 s), or connects by itself (about 2 s).

Needs the .NET 8 Desktop Runtime, and the buds paired and connected to the PC.

## Limits

- Only one program per PC can hold the control channel. Close other earbud apps on this PC.
- Noise control changes are refused when neither earbud is in an ear. The buds enforce this.
- The case reports its battery only while its lid is open.
- Not included: custom EQ, hearing profile, the modes the hold gesture cycles through, Hi-Res and
  3D audio (reported to do nothing on this model), firmware updates (never, on purpose).

## Build and test

    dotnet test tests/NordBuds.Tests
    dotnet publish src/NordBuds.Tray -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
    dotnet publish src/NordBuds.Cli  -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist

Set `NORDBUDS_TRACE=1` to log frames (CLI: stderr, tray: `%TEMP%\nordbuds-trace.log`).
The wire format is in [PROTOCOL.md](PROTOCOL.md).

## Credits

Starting point: balv1nder/Cracked-Oneplus_NordBuds4Pro, a fork of Vedant1521/Cracked-Oneplus_buds.
Command ids came from the protocol notes of Gadgetbridge (AGPL-3.0) and QuickBuds (GPL-3.0). The code
here is written from scratch; everything in PROTOCOL.md was checked on real buds unless marked.

## License

MIT, see [LICENSE](LICENSE).
