# Headless CLI & Research Data Export (Issue #29)

`weatheranalyser-cli` (`src/WeatherAnalyser.Cli`) runs offline against the local WeatherAnalyser cache with zero WPF or network dependencies.

## Commands

```powershell
# List cached cities and coverage
dotnet run --project src/WeatherAnalyser.Cli -- cache list

# Run deterministic offline analysis (writes manifest.json, CSV, XLSX, and hourly Parquet per city)
dotnet run --project src/WeatherAnalyser.Cli -- analyse --cities 756135,2643743 --years 2006-2025 --window 17:00-19:00 --out artifacts/research

# Bulk-rank cached cities using the analytical cache (CSV or XLSX)
dotnet run --project src/WeatherAnalyser.Cli -- rank --years 2006-2025 --window all --month 7 --out artifacts/july-rankings.xlsx

# Export a single cached city's hourly UTC series to Apache Parquet
dotnet run --project src/WeatherAnalyser.Cli -- export-parquet --city 756135 --years 2006-2025 --out artifacts/warsaw.parquet
```

Pass `--cache <dir>` to override the default `%LOCALAPPDATA%\WeatherAnalyser` cache directory.

## Python Interoperability

Parquet files use standard Apache Parquet 1.0 (`PLAIN` + `RLE` definition levels, preserving missing observations as native nulls) and embed provenance in Parquet key-value metadata alongside `manifest.json`:

```python
import json
import pandas as pd
import pyarrow.parquet as pq

# Load manifest provenance
with open("artifacts/research/manifest.json", encoding="utf-8") as f:
    manifest = json.load(f)

# Load hourly UTC series with native nulls
table = pq.read_table("artifacts/research/city-756135.parquet")
print(table.schema.metadata)  # city, timezone, provider, model, ERA5 grid
df = table.to_pandas()
df["utc_time"] = pd.to_datetime(df["utc_unix_seconds"], unit="s", utc=True)
```
