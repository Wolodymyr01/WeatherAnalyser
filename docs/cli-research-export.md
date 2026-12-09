# Headless CLI & Research Data Export (Issue #29)

`weatheranalyser-cli` (`src/WeatherAnalyser.Cli`) runs offline against the local WeatherAnalyser cache with zero WPF or network dependencies.

## Commands

```powershell
# List cached cities and coverage (defaults to era5; pass --provider era5-land for ERA5-Land)
dotnet run --project src/WeatherAnalyser.Cli -- cache list --provider era5

# Run deterministic offline analysis (writes manifest.json, CSV, XLSX, and hourly Parquet per city)
dotnet run --project src/WeatherAnalyser.Cli -- analyse --cities 756135,2643743 --years 2006-2025 --window 17:00-19:00 --provider era5-land --out artifacts/research

# Export a self-contained reproducible research package (.zip with manifest.json, CSV/XLSX tables, and hourly Parquet)
dotnet run --project src/WeatherAnalyser.Cli -- export-package --cities 756135,2643743 --years 2006-2025 --window 17:00-19:00 --provider era5 --out artifacts/research-package.zip

# Bulk-rank cached cities using the analytical cache (CSV or XLSX)
dotnet run --project src/WeatherAnalyser.Cli -- rank --years 2006-2025 --window all --month 7 --provider era5 --out artifacts/july-rankings.xlsx

# Export a single cached city's hourly UTC series to Apache Parquet
dotnet run --project src/WeatherAnalyser.Cli -- export-parquet --city 756135 --years 2006-2025 --provider era5-land --out artifacts/warsaw.parquet
```

Pass `--cache <dir>` to override the default `%LOCALAPPDATA%\WeatherAnalyser` cache directory, and `--provider <era5|era5-land>` to select the provider-isolated archive (`era5-v2` vs `era5-land-v1`). Unsupported providers fail with exit code `1`.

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
