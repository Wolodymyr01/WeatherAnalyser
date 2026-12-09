using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace WeatherAnalyser.Core;

public enum ParquetPhysicalType
{
    Int32 = 1,
    Int64 = 2,
    Float = 4,
    Double = 5,
    ByteArray = 6
}

public sealed record ParquetColumn(string Name, ParquetPhysicalType Type, bool Optional, object?[] Values, bool IsUtf8 = false);

public sealed record ParquetReadResult(
    long RowCount,
    string? CreatedBy,
    IReadOnlyDictionary<string, string> Metadata,
    IReadOnlyDictionary<string, object?[]> Columns);

/// <summary>
/// Pure-managed, zero-dependency Apache Parquet 1.0 writer and reader (UNCOMPRESSED, PLAIN + RLE definition levels,
/// Thrift Compact Protocol metadata) for deterministic Python/pandas/pyarrow/polars interoperability.
/// </summary>
public static class ParquetExport
{
    private static readonly byte[] Magic = "PAR1"u8.ToArray();

    public static void WriteHourlyHistory(string path, CityHistory history, YearRange range,
        IReadOnlyDictionary<string, string>? extraMetadata = null)
    {
        var utcTimes = new List<object?>();
        var temps = new List<object?>();
        var precips = new List<object?>();
        var rains = new List<object?>();
        var snows = new List<object?>();
        var codes = new List<object?>();

        DatasetIdentity? dataset = null;
        var presentYears = new List<int>();
        var missingYears = new List<int>();
        int validTemp = 0, validPrecip = 0, validRain = 0, validSnow = 0, validCode = 0;
        for (var year = range.First; year <= range.Last; year++)
        {
            if (!history.Chunks.TryGetValue(year, out var chunk))
            {
                missingYears.Add(year);
                continue;
            }
            if (!chunk.Dataset.IsSupported)
                throw new InvalidDataException($"Cannot export unsupported dataset identity for year {year} to Parquet.");
            if (dataset is null) dataset = chunk.Dataset;
            else if (chunk.Dataset != dataset)
                throw new InvalidDataException(
                    $"Cannot export mixed dataset identities to Parquet ({dataset.Provider}/{dataset.Model} vs {chunk.Dataset.Provider}/{chunk.Dataset.Model} in year {year}).");

            presentYears.Add(year);
            for (var i = 0; i < chunk.Hours.Length; i++)
            {
                var h = chunk.Hours[i];
                utcTimes.Add(chunk.StartUtc + i * 3600L);
                if (float.IsFinite(h.Temperature)) { temps.Add((double)h.Temperature); validTemp++; } else temps.Add(null);
                if (float.IsFinite(h.Precipitation)) { precips.Add((double)h.Precipitation); validPrecip++; } else precips.Add(null);
                if (float.IsFinite(h.Rain)) { rains.Add((double)h.Rain); validRain++; } else rains.Add(null);
                if (float.IsFinite(h.Snow)) { snows.Add((double)h.Snow); validSnow++; } else snows.Add(null);
                if (h.Code >= 0) { codes.Add((int)h.Code); validCode++; } else codes.Add(null);
            }
        }

        var sourceFingerprint = presentYears.Count > 0 ? SourceFingerprint.ForHistory(history, range) : "";
        var metadata = new Dictionary<string, string>
        {
            ["weatheranalyser.app_version"] = ProductVersion.PublicVersion,
            ["weatheranalyser.manifest_schema"] = AnalysisManifest.CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture),
            ["weatheranalyser.city_id"] = history.City.Id.ToString(CultureInfo.InvariantCulture),
            ["weatheranalyser.city"] = history.City.Location,
            ["weatheranalyser.timezone"] = history.City.TimeZone,
            ["weatheranalyser.years"] = $"{range.First}-{range.Last}",
            ["weatheranalyser.complete_coverage"] = (missingYears.Count == 0).ToString().ToLowerInvariant(),
            ["weatheranalyser.present_years"] = string.Join(",", presentYears),
            ["weatheranalyser.missing_years"] = string.Join(",", missingYears),
            ["weatheranalyser.row_count"] = utcTimes.Count.ToString(CultureInfo.InvariantCulture),
            ["weatheranalyser.valid_temperature_rows"] = validTemp.ToString(CultureInfo.InvariantCulture),
            ["weatheranalyser.valid_precipitation_rows"] = validPrecip.ToString(CultureInfo.InvariantCulture),
            ["weatheranalyser.valid_rain_rows"] = validRain.ToString(CultureInfo.InvariantCulture),
            ["weatheranalyser.valid_snowfall_rows"] = validSnow.ToString(CultureInfo.InvariantCulture),
            ["weatheranalyser.valid_weather_code_rows"] = validCode.ToString(CultureInfo.InvariantCulture),
            ["weatheranalyser.actual_start_utc"] = utcTimes.Count > 0 ? Convert.ToInt64(utcTimes[0], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) : "",
            ["weatheranalyser.actual_end_utc"] = utcTimes.Count > 0 ? Convert.ToInt64(utcTimes[^1], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) : "",
            ["weatheranalyser.provider"] = dataset?.Provider ?? "Unknown",
            ["weatheranalyser.model"] = dataset?.Model ?? "Unknown",
            ["weatheranalyser.resolution_degrees"] = dataset is { } res ? res.ResolutionDegrees.ToString("G", CultureInfo.InvariantCulture) : "",
            ["weatheranalyser.grid"] = dataset is { } d
                ? string.Create(CultureInfo.InvariantCulture, $"{d.Latitude:0.####},{d.Longitude:0.####},{d.Elevation:0.##}")
                : "",
            ["weatheranalyser.source_fingerprint"] = sourceFingerprint
        };
        if (extraMetadata is not null)
        {
            foreach (var (k, v) in extraMetadata) metadata[k] = v;
        }

        ParquetColumn[] columns =
        [
            new("utc_unix_seconds", ParquetPhysicalType.Int64, false, utcTimes.ToArray()),
            new("temperature_2m_c", ParquetPhysicalType.Double, true, temps.ToArray()),
            new("precipitation_mm", ParquetPhysicalType.Double, true, precips.ToArray()),
            new("rain_mm", ParquetPhysicalType.Double, true, rains.ToArray()),
            new("snowfall_cm", ParquetPhysicalType.Double, true, snows.ToArray()),
            new("weather_code", ParquetPhysicalType.Int32, true, codes.ToArray())
        ];

        Write(path, columns, metadata);
    }

    public static void Write(string path, IReadOnlyList<ParquetColumn> columns, IReadOnlyDictionary<string, string>? metadata = null)
    {
        if (columns.Count == 0) throw new ArgumentException("At least one column is required.", nameof(columns));
        var rowCount = columns[0].Values.Length;
        if (columns.Any(c => c.Values.Length != rowCount))
            throw new ArgumentException("All Parquet columns must have the same row count.", nameof(columns));

        WeatherCache.WriteAtomically(path, stream =>
        {
            stream.Write(Magic);
            var chunkInfos = new List<WrittenColumnChunk>(columns.Count);
            long totalRowGroupBytes = 0;

            if (rowCount > 0)
            {
                foreach (var col in columns)
                {
                    var pageOffset = stream.Position;
                    var pagePayload = EncodePagePayload(col);
                    var pageHeader = EncodeDataPageHeader(rowCount, pagePayload.Length);
                    stream.Write(pageHeader);
                    stream.Write(pagePayload);
                    var chunkBytes = pageHeader.Length + pagePayload.Length;
                    totalRowGroupBytes += chunkBytes;
                    chunkInfos.Add(new WrittenColumnChunk(col, pageOffset, chunkBytes));
                }
            }

            var footerBytes = EncodeFileMetaData(columns, chunkInfos, rowCount, totalRowGroupBytes, metadata);
            stream.Write(footerBytes);
            Span<byte> lenBytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(lenBytes, footerBytes.Length);
            stream.Write(lenBytes);
            stream.Write(Magic);
        });
    }

    public static ParquetReadResult Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12 || !bytes.AsSpan(0, 4).SequenceEqual(Magic) || !bytes.AsSpan(bytes.Length - 4, 4).SequenceEqual(Magic))
            throw new InvalidDataException("Invalid Parquet magic header or footer.");
        var footerLen = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(bytes.Length - 8, 4));
        if (footerLen <= 0 || footerLen > bytes.Length - 12)
            throw new InvalidDataException("Invalid Parquet footer length.");

        var footerOffset = bytes.Length - 8 - footerLen;
        var reader = new ThriftCompactReader(bytes, footerOffset, footerLen);
        var meta = ReadFileMetaData(ref reader);

        var columns = new Dictionary<string, object?[]>(StringComparer.Ordinal);
        foreach (var chunk in meta.Columns)
        {
            var schemaCol = meta.Schema.First(s => s.Name == chunk.Name);
            var pageReader = new ThriftCompactReader(bytes, (int)chunk.DataPageOffset, bytes.Length - (int)chunk.DataPageOffset);
            var (numValues, payloadSize) = ReadDataPageHeader(ref pageReader);
            var payloadStart = pageReader.Position;
            var values = DecodePagePayload(bytes, payloadStart, payloadSize, schemaCol, numValues);
            columns[chunk.Name] = values;
        }

        return new ParquetReadResult(meta.NumRows, meta.CreatedBy, meta.Metadata, columns);
    }

    private static byte[] EncodePagePayload(ParquetColumn col)
    {
        using var ms = new MemoryStream();
        if (col.Optional)
        {
            var defBytes = EncodeRleDefinitionLevels(col.Values);
            Span<byte> len = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(len, defBytes.Length);
            ms.Write(len);
            ms.Write(defBytes);
        }

        Span<byte> buf8 = stackalloc byte[8];
        Span<byte> buf4 = stackalloc byte[4];
        foreach (var value in col.Values)
        {
            if (value is null)
            {
                if (!col.Optional) throw new InvalidDataException($"Null value in required column '{col.Name}'.");
                continue;
            }
            switch (col.Type)
            {
                case ParquetPhysicalType.Int32:
                    BinaryPrimitives.WriteInt32LittleEndian(buf4, Convert.ToInt32(value, CultureInfo.InvariantCulture));
                    ms.Write(buf4);
                    break;
                case ParquetPhysicalType.Int64:
                    BinaryPrimitives.WriteInt64LittleEndian(buf8, Convert.ToInt64(value, CultureInfo.InvariantCulture));
                    ms.Write(buf8);
                    break;
                case ParquetPhysicalType.Float:
                    BinaryPrimitives.WriteSingleLittleEndian(buf4, Convert.ToSingle(value, CultureInfo.InvariantCulture));
                    ms.Write(buf4);
                    break;
                case ParquetPhysicalType.Double:
                    BinaryPrimitives.WriteDoubleLittleEndian(buf8, Convert.ToDouble(value, CultureInfo.InvariantCulture));
                    ms.Write(buf8);
                    break;
                case ParquetPhysicalType.ByteArray:
                    var utf8 = Encoding.UTF8.GetBytes(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
                    BinaryPrimitives.WriteInt32LittleEndian(buf4, utf8.Length);
                    ms.Write(buf4);
                    ms.Write(utf8);
                    break;
                default:
                    throw new NotSupportedException($"Unsupported Parquet type {col.Type}.");
            }
        }
        return ms.ToArray();
    }

    private static byte[] EncodeRleDefinitionLevels(object?[] values)
    {
        using var ms = new MemoryStream();
        var i = 0;
        while (i < values.Length)
        {
            var present = values[i] is not null ? (byte)1 : (byte)0;
            var run = 1;
            while (i + run < values.Length && (values[i + run] is not null ? 1 : 0) == present) run++;
            WriteUnsignedVarInt(ms, (uint)(run << 1)); // RLE run header: LSB = 0
            ms.WriteByte(present);
            i += run;
        }
        return ms.ToArray();
    }

    private static object?[] DecodePagePayload(byte[] data, int offset, int length, ParsedSchemaCol col, int numValues)
    {
        var pos = offset;
        bool[] present = new bool[numValues];
        if (col.Optional)
        {
            var rleLen = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4));
            pos += 4;
            var rleEnd = pos + rleLen;
            var idx = 0;
            while (pos < rleEnd && idx < numValues)
            {
                var header = ReadUnsignedVarInt(data, ref pos);
                if ((header & 1) == 0)
                {
                    var run = (int)(header >> 1);
                    var level = data[pos++];
                    for (var k = 0; k < run && idx < numValues; k++) present[idx++] = level != 0;
                }
                else
                {
                    var groups = (int)(header >> 1);
                    for (var g = 0; g < groups; g++)
                    {
                        var b = data[pos++];
                        for (var bit = 0; bit < 8 && idx < numValues; bit++) present[idx++] = ((b >> bit) & 1) != 0;
                    }
                }
            }
            pos = rleEnd;
        }
        else
        {
            Array.Fill(present, true);
        }

        var result = new object?[numValues];
        for (var i = 0; i < numValues; i++)
        {
            if (!present[i]) continue;
            switch (col.Type)
            {
                case ParquetPhysicalType.Int32:
                    result[i] = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4));
                    pos += 4;
                    break;
                case ParquetPhysicalType.Int64:
                    result[i] = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(pos, 8));
                    pos += 8;
                    break;
                case ParquetPhysicalType.Float:
                    result[i] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos, 4));
                    pos += 4;
                    break;
                case ParquetPhysicalType.Double:
                    result[i] = BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(pos, 8));
                    pos += 8;
                    break;
                case ParquetPhysicalType.ByteArray:
                    var strLen = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4));
                    pos += 4;
                    result[i] = Encoding.UTF8.GetString(data, pos, strLen);
                    pos += strLen;
                    break;
            }
        }
        return result;
    }

    private static byte[] EncodeDataPageHeader(int numValues, int payloadSize)
    {
        var w = new ThriftCompactWriter();
        w.WriteI32Field(1, 0); // PageType.DATA_PAGE
        w.WriteI32Field(2, payloadSize);
        w.WriteI32Field(3, payloadSize);
        w.BeginStructField(5); // DataPageHeader
        w.WriteI32Field(1, numValues);
        w.WriteI32Field(2, 0); // Encoding.PLAIN
        w.WriteI32Field(3, 3); // Encoding.RLE
        w.WriteI32Field(4, 3); // Encoding.RLE
        w.EndStruct();
        w.EndStruct();
        return w.ToArray();
    }

    private static byte[] EncodeFileMetaData(
        IReadOnlyList<ParquetColumn> columns,
        List<WrittenColumnChunk> chunks,
        int rowCount,
        long totalRowGroupBytes,
        IReadOnlyDictionary<string, string>? metadata)
    {
        var w = new ThriftCompactWriter();
        w.WriteI32Field(1, 1); // version = 1

        // field 2: schema (list<SchemaElement>)
        w.BeginListField(2, ThriftType.Struct, columns.Count + 1);
        // Root element
        w.BeginStruct();
        w.WriteStringField(4, "weather_analyser");
        w.WriteI32Field(5, columns.Count);
        w.EndStruct();
        // Column elements
        foreach (var col in columns)
        {
            w.BeginStruct();
            w.WriteI32Field(1, (int)col.Type);
            w.WriteI32Field(3, col.Optional ? 1 : 0); // FieldRepetitionType: REQUIRED=0, OPTIONAL=1, REPEATED=2
            w.WriteStringField(4, col.Name);
            if (col.IsUtf8 && col.Type == ParquetPhysicalType.ByteArray)
                w.WriteI32Field(6, 0); // ConvertedType.UTF8
            w.EndStruct();
        }

        // field 3: num_rows
        w.WriteI64Field(3, rowCount);

        // field 4: row_groups (list<RowGroup>)
        if (rowCount == 0)
        {
            w.BeginListField(4, ThriftType.Struct, 0);
        }
        else
        {
            w.BeginListField(4, ThriftType.Struct, 1);
            w.BeginStruct();
            // RowGroup.columns (field 1)
            w.BeginListField(1, ThriftType.Struct, chunks.Count);
            foreach (var chunk in chunks)
            {
                w.BeginStruct();
                w.WriteI64Field(2, chunk.PageOffset); // file_offset
                w.BeginStructField(3); // ColumnMetaData
                w.WriteI32Field(1, (int)chunk.Column.Type);
                w.BeginListField(2, ThriftType.I32, 2); // encodings
                w.WriteZigZag32(0); // PLAIN
                w.WriteZigZag32(3); // RLE
                w.BeginListField(3, ThriftType.Binary, 1); // path_in_schema
                w.WriteStringValue(chunk.Column.Name);
                w.WriteI32Field(4, 0); // CompressionCodec.UNCOMPRESSED
                w.WriteI64Field(5, rowCount);
                w.WriteI64Field(6, chunk.TotalBytes);
                w.WriteI64Field(7, chunk.TotalBytes);
                w.WriteI64Field(9, chunk.PageOffset);
                w.EndStruct();
                w.EndStruct();
            }
            w.WriteI64Field(2, totalRowGroupBytes);
            w.WriteI64Field(3, rowCount);
            w.EndStruct();
        }

        // field 5: key_value_metadata
        if (metadata is { Count: > 0 })
        {
            w.BeginListField(5, ThriftType.Struct, metadata.Count);
            foreach (var (k, v) in metadata.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                w.BeginStruct();
                w.WriteStringField(1, k);
                w.WriteStringField(2, v);
                w.EndStruct();
            }
        }

        // field 6: created_by
        w.WriteStringField(6, "WeatherAnalyser");
        w.EndStruct();
        return w.ToArray();
    }

    private static (int NumValues, int PayloadSize) ReadDataPageHeader(ref ThriftCompactReader r)
    {
        int numValues = 0, payloadSize = 0;
        r.BeginStruct();
        while (r.ReadFieldHeader(out var fieldId, out var type))
        {
            if (fieldId == 2 && type == ThriftType.I32) payloadSize = r.ReadI32();
            else if (fieldId == 5 && type == ThriftType.Struct)
            {
                r.BeginStruct();
                while (r.ReadFieldHeader(out var subId, out var subType))
                {
                    if (subId == 1 && subType == ThriftType.I32) numValues = r.ReadI32();
                    else r.Skip(subType);
                }
                r.EndStruct();
            }
            else r.Skip(type);
        }
        r.EndStruct();
        return (numValues, payloadSize);
    }

    private static ParsedFileMeta ReadFileMetaData(ref ThriftCompactReader r)
    {
        var schema = new List<ParsedSchemaCol>();
        var chunks = new List<ParsedChunk>();
        var kv = new Dictionary<string, string>(StringComparer.Ordinal);
        long numRows = 0;
        string? createdBy = null;

        r.BeginStruct();
        while (r.ReadFieldHeader(out var fieldId, out var type))
        {
            if (fieldId == 2 && type == ThriftType.List)
            {
                var (elemType, count) = r.ReadListHeader();
                for (var i = 0; i < count; i++)
                {
                    ParquetPhysicalType? ptype = null;
                    var optional = false;
                    var name = "";
                    r.BeginStruct();
                    while (r.ReadFieldHeader(out var sf, out var st))
                    {
                        if (sf == 1 && st == ThriftType.I32) ptype = (ParquetPhysicalType)r.ReadI32();
                        else if (sf == 3 && st == ThriftType.I32) optional = r.ReadI32() == 1;
                        else if (sf == 4 && st == ThriftType.Binary) name = r.ReadString();
                        else r.Skip(st);
                    }
                    r.EndStruct();
                    if (ptype.HasValue) schema.Add(new(name, ptype.Value, optional));
                }
            }
            else if (fieldId == 3 && type == ThriftType.I64) numRows = r.ReadI64();
            else if (fieldId == 4 && type == ThriftType.List)
            {
                var (_, rgCount) = r.ReadListHeader();
                for (var rg = 0; rg < rgCount; rg++)
                {
                    r.BeginStruct();
                    while (r.ReadFieldHeader(out var rf, out var rt))
                    {
                        if (rf == 1 && rt == ThriftType.List)
                        {
                            var (_, colCount) = r.ReadListHeader();
                            for (var c = 0; c < colCount; c++)
                            {
                                string colName = "";
                                long pageOffset = 0;
                                r.BeginStruct();
                                while (r.ReadFieldHeader(out var cf, out var ct))
                                {
                                    if (cf == 3 && ct == ThriftType.Struct)
                                    {
                                        r.BeginStruct();
                                        while (r.ReadFieldHeader(out var mf, out var mt))
                                        {
                                            if (mf == 3 && mt == ThriftType.List)
                                            {
                                                var (_, pCount) = r.ReadListHeader();
                                                for (var p = 0; p < pCount; p++) colName = r.ReadString();
                                            }
                                            else if (mf == 9 && mt == ThriftType.I64) pageOffset = r.ReadI64();
                                            else r.Skip(mt);
                                        }
                                        r.EndStruct();
                                    }
                                    else r.Skip(ct);
                                }
                                r.EndStruct();
                                chunks.Add(new(colName, pageOffset));
                            }
                        }
                        else r.Skip(rt);
                    }
                    r.EndStruct();
                }
            }
            else if (fieldId == 5 && type == ThriftType.List)
            {
                var (_, kvCount) = r.ReadListHeader();
                for (var i = 0; i < kvCount; i++)
                {
                    string k = "", v = "";
                    r.BeginStruct();
                    while (r.ReadFieldHeader(out var kf, out var kt))
                    {
                        if (kf == 1 && kt == ThriftType.Binary) k = r.ReadString();
                        else if (kf == 2 && kt == ThriftType.Binary) v = r.ReadString();
                        else r.Skip(kt);
                    }
                    r.EndStruct();
                    kv[k] = v;
                }
            }
            else if (fieldId == 6 && type == ThriftType.Binary) createdBy = r.ReadString();
            else r.Skip(type);
        }
        r.EndStruct();
        return new(numRows, createdBy, schema, chunks, kv);
    }

    private static void WriteUnsignedVarInt(Stream s, uint value)
    {
        while (value >= 0x80)
        {
            s.WriteByte((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }
        s.WriteByte((byte)value);
    }

    private static uint ReadUnsignedVarInt(byte[] data, ref int pos)
    {
        uint result = 0;
        var shift = 0;
        while (true)
        {
            var b = data[pos++];
            result |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
        }
    }

    private sealed record WrittenColumnChunk(ParquetColumn Column, long PageOffset, int TotalBytes);
    private sealed record ParsedSchemaCol(string Name, ParquetPhysicalType Type, bool Optional);
    private sealed record ParsedChunk(string Name, long DataPageOffset);
    private sealed record ParsedFileMeta(long NumRows, string? CreatedBy, List<ParsedSchemaCol> Schema,
        List<ParsedChunk> Columns, Dictionary<string, string> Metadata);

    private enum ThriftType : byte
    {
        Stop = 0,
        BoolTrue = 1,
        BoolFalse = 2,
        Byte = 3,
        I16 = 4,
        I32 = 5,
        I64 = 6,
        Double = 7,
        Binary = 8,
        List = 9,
        Set = 10,
        Map = 11,
        Struct = 12
    }

    private sealed class ThriftCompactWriter
    {
        private readonly MemoryStream ms = new();
        private readonly Stack<short> lastFields = new();
        private short lastFieldId;

        public void BeginStruct() { lastFields.Push(lastFieldId); lastFieldId = 0; }
        public void BeginStructField(short fieldId) { WriteFieldHeader(fieldId, ThriftType.Struct); BeginStruct(); }
        public void EndStruct() { ms.WriteByte(0); lastFieldId = lastFields.Count > 0 ? lastFields.Pop() : (short)0; }

        public void WriteI32Field(short fieldId, int value) { WriteFieldHeader(fieldId, ThriftType.I32); WriteZigZag32(value); }
        public void WriteI64Field(short fieldId, long value) { WriteFieldHeader(fieldId, ThriftType.I64); WriteZigZag64(value); }
        public void WriteStringField(short fieldId, string value) { WriteFieldHeader(fieldId, ThriftType.Binary); WriteStringValue(value); }

        public void BeginListField(short fieldId, ThriftType elemType, int count)
        {
            WriteFieldHeader(fieldId, ThriftType.List);
            if (count < 15) ms.WriteByte((byte)((count << 4) | (byte)elemType));
            else { ms.WriteByte((byte)(0xF0 | (byte)elemType)); WriteVarUInt64((ulong)count); }
        }

        public void WriteStringValue(string value)
        {
            var utf8 = Encoding.UTF8.GetBytes(value);
            WriteVarUInt64((ulong)utf8.Length);
            ms.Write(utf8);
        }

        public void WriteZigZag32(int value) => WriteVarUInt64((uint)((value << 1) ^ (value >> 31)));
        public void WriteZigZag64(long value) => WriteVarUInt64((ulong)((value << 1) ^ (value >> 63)));

        public byte[] ToArray() => ms.ToArray();

        private void WriteFieldHeader(short fieldId, ThriftType type)
        {
            var delta = fieldId - lastFieldId;
            if (delta is > 0 and <= 15) ms.WriteByte((byte)((delta << 4) | (byte)type));
            else { ms.WriteByte((byte)type); WriteZigZag32(fieldId); }
            lastFieldId = fieldId;
        }

        private void WriteVarUInt64(ulong value)
        {
            while (value >= 0x80)
            {
                ms.WriteByte((byte)((value & 0x7F) | 0x80));
                value >>= 7;
            }
            ms.WriteByte((byte)value);
        }
    }

    private struct ThriftCompactReader(byte[] data, int offset, int length)
    {
        private readonly Stack<short> lastFields = new();
        private short lastFieldId = 0;
        private readonly int end = offset + length;
        public int Position { get; private set; } = offset;

        public void BeginStruct() { lastFields.Push(lastFieldId); lastFieldId = 0; }
        public void EndStruct() { lastFieldId = lastFields.Count > 0 ? lastFields.Pop() : (short)0; }

        public bool ReadFieldHeader(out short fieldId, out ThriftType type)
        {
            var b = data[Position++];
            if (b == 0) { fieldId = 0; type = ThriftType.Stop; return false; }
            type = (ThriftType)(b & 0x0F);
            var delta = (b >> 4) & 0x0F;
            fieldId = delta == 0 ? (short)ReadI32() : (short)(lastFieldId + delta);
            lastFieldId = fieldId;
            return true;
        }

        public (ThriftType ElemType, int Count) ReadListHeader()
        {
            var b = data[Position++];
            var size = (b >> 4) & 0x0F;
            var elem = (ThriftType)(b & 0x0F);
            if (size == 15) size = (int)ReadVarUInt64();
            return (elem, size);
        }

        public int ReadI32()
        {
            var n = (uint)ReadVarUInt64();
            return (int)((n >> 1) ^ (uint)-(int)(n & 1));
        }

        public long ReadI64()
        {
            var n = ReadVarUInt64();
            return (long)(n >> 1) ^ -(long)(n & 1);
        }

        public string ReadString()
        {
            var len = (int)ReadVarUInt64();
            var str = Encoding.UTF8.GetString(data, Position, len);
            Position += len;
            return str;
        }

        public void Skip(ThriftType type)
        {
            switch (type)
            {
                case ThriftType.BoolTrue or ThriftType.BoolFalse: break;
                case ThriftType.Byte: Position++; break;
                case ThriftType.I16 or ThriftType.I32: ReadI32(); break;
                case ThriftType.I64: ReadI64(); break;
                case ThriftType.Double: Position += 8; break;
                case ThriftType.Binary: Position += (int)ReadVarUInt64(); break;
                case ThriftType.List or ThriftType.Set:
                    var (elem, count) = ReadListHeader();
                    for (var i = 0; i < count; i++) Skip(elem);
                    break;
                case ThriftType.Map:
                    var mapSize = (int)ReadVarUInt64();
                    if (mapSize > 0)
                    {
                        var kvTypes = data[Position++];
                        var kt = (ThriftType)((kvTypes >> 4) & 0x0F);
                        var vt = (ThriftType)(kvTypes & 0x0F);
                        for (var i = 0; i < mapSize; i++) { Skip(kt); Skip(vt); }
                    }
                    break;
                case ThriftType.Struct:
                    BeginStruct();
                    while (ReadFieldHeader(out _, out var sub)) Skip(sub);
                    EndStruct();
                    break;
            }
            if (Position > end) throw new InvalidDataException("Unexpected end of Parquet metadata.");
        }

        private ulong ReadVarUInt64()
        {
            ulong result = 0;
            var shift = 0;
            while (true)
            {
                var b = data[Position++];
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
        }
    }
}
