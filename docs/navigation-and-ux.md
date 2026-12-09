# Task-Oriented Navigation & UX Mapping (Issue #57)

Open **Go to** to navigate by task or choose a destination from the tabs. Seasonal research tables use the season as the row and a column per city for the selected metric. The seasonal chart uses the comparison's city colours.

## Legacy Tab to User-Task Mapping

| User Task | Shortcut | Active Views | Shared Export View IDs | Extension Slot For |
| :--- | :--- | :--- | :--- | :--- |
| **Overview** | `Ctrl+1` | Temperature, Precipitation & Sky, Climate passport | `temperature`, `optional`, `passport` | — |
| **Compare** | `Ctrl+2` | Statistics & Trends, Risk & Extremes, Provider comparison, Climate stability | `trends`, `probabilities`, `extremes`, `provider-diagnostics`, `stability` | — |
| **Explore** | `Ctrl+3` | Metrics & Map, Comfort rankings, Climate analogues, Multi-criteria discovery | `rankings`, `comfort-rankings`, `analogues`, `discovery` | — |
| **Plan** | `Ctrl+4` | Travel & Comfort (`TravelComfortTab` — Travel Planner, Comfort Profile) | `travel`, `comfort` | — |
| **Research** | `Ctrl+5` | Data & Cache (`CachePanel`), Unified Export (`ExportAnalysisButton`), Help & About (`HelpTab`) | Current view / Full dataset / `.zip` Research Package / `.manifest.json` | — |

## Architectural Contract

- `NavigationCatalog` (`src/WeatherAnalyser/Application/NavigationCatalog.cs`) is the single declarative registry of active slots (zero placeholders or dead controls).
- New modules register a `NavigationSlot` inside an existing `NavigationTask` and implement `IAnalyticalViewExporter` (`ExportPipeline`) rather than adding new top-level tabs or `MainWindow` mutable state.
- Shared session context (selected cities, active archive provider `ERA5`/`ERA5-Land`, historical period, local time window) is owned by `AnalysisSessionStore` and displayed in the top context pill (`CoverageStatus`).
- Climate analogue and discovery calculations use complete shared seasons for their physical climate features. The score covers at least 80% of the possible years, excluding the first winter when its December is outside the period. Enable optional weather, comfort, and stability criteria when the displayed comparison has complete data over the requested period. Optional winter weather is unavailable in the seasonal context.
