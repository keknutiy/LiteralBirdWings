# Literal Bird Wings (source)
Improvements are welcome. Unofficial fan mod for Peripeteia.

## Build
1. Install the .NET SDK (8 or newer).
2. Create a `lib` folder next to `Wingsuit.csproj`.
3. From your own game folder, copy into it the DLLs from `BepInEx/interop` and `BepInEx/core`.
4. Run `dotnet build -c Release`. The result is `bin/Release/netstandard2.1/BirdWings.dll`.

## Files
- `Plugin.cs`: settings, presets, flight
- `Effects.cs`: pose, hands, camera and sound effects
- `Extras.cs`: wings, icons, ledge and body handling

Do not commit or share the game's DLLs.
