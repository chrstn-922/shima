# Data Model: Island Frame / Border Style Presets

## Enum: `IslandBorderStyle` (`Shima.Core.Contracts`)
- `Classic = 0` (Default: preserves `BorderGlassmorphism` under Glassmorphism, `BorderHairline` under Solid Dark)
- `ThinMono = 1` (Crisp `1px` high-contrast monochrome outline via `BorderThinMono`)
- `AuroraGlow = 2` (Multi-stop teal/cyan/blue/magenta/amber gradient stroke `1.5px` + soft outer multicolor ambient glow)

## Contracts & Persistence
- `AppPreferencesSnapshot.BorderStyle` (`IslandBorderStyle`, default `Classic`)
- `AppPreferences.BorderStyle` (`IslandBorderStyle`, default `Classic`, with `IslandBorderStyleJsonConverter` accepting string/numeric JSON and normalizing undefined values to `Classic`)
- `AppPreferencesService.SaveAsync` & `ToSnapshot` map `BorderStyle` atomically into `config/settings.json`
