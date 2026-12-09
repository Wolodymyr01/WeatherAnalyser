using System.IO.Compression;
using System.Buffers.Binary;
using System.Text;

namespace WeatherAnalyser.Core;

public sealed partial class WeatherCache
{
    private const int OptionalFormat = 1;

    private static IEnumerable<FileInfo> OptionalFiles(string directory) =>
        Directory.Exists(directory) ? new DirectoryInfo(directory).EnumerateFiles("*.optional.gz") : [];

    private string OptionalPath(int cityId, int year, WeatherGroup group) =>
        Path.Combine(CityDirectory(cacheRoot, cityId), FormattableString.Invariant($"{year}.{(int)group}.optional.gz"));

    public OptionalChunk? ReadOptional(City city, int year, WeatherGroup group)
    {
        if (!ArchiveProviderSpec.For(provider).SupportsOptionalGroup(group)) return null;
        try
        {
            using var file = OpenFile(OptionalPath(city.Id, year, group));
            using var reader = new BinaryReader(new GZipStream(file, CompressionMode.Decompress, leaveOpen: true));
            if (reader.ReadInt32() != OptionalFormat || reader.ReadInt32() != (int)group)
                throw new InvalidDataException("Unknown optional archive format or variable group.");
            var start = reader.ReadInt64();
            var count = reader.ReadInt32();
            var identity = OptionalWeather.Identity(group, reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), provider);
            ValidateHeader(year, start, count, DatasetIdentity.ForProvider(provider, identity.Latitude, identity.Longitude, identity.Elevation));
            ReadField(reader, identity.Provider);
            ReadField(reader, identity.Model);
            ReadField(reader, identity.VariablesAndUnits);
            if (reader.ReadDouble() != identity.ResolutionDegrees || reader.ReadInt32() != identity.Schema)
                throw new InvalidDataException("The optional archive schema or resolution is unsupported.");
            var fields = OptionalWeather.Fields(group);
            var columns = new float[fields.Count][];
            for (var field = 0; field < columns.Length; field++)
            {
                var values = new float[count];
                for (var index = 0; index < count; index++)
                {
                    var value = reader.ReadSingle();
                    if (!float.IsNaN(value) && !fields[field].IsValid(value))
                        throw new InvalidDataException("Invalid optional weather measurement.");
                    values[index] = value;
                }
                columns[field] = values;
            }
            if (reader.BaseStream.ReadByte() != -1) throw new InvalidDataException("Unexpected optional archive payload length.");
            var fieldBytes = new[] { identity.Provider, identity.Model, identity.VariablesAndUnits }.Sum(field =>
            {
                var bytes = Encoding.UTF8.GetByteCount(field);
                var size = 1;
                for (var remaining = bytes; remaining >= 128; remaining >>= 7) size++;
                return bytes + size;
            });
            file.Seek(-4, SeekOrigin.End);
            Span<byte> sizeBytes = stackalloc byte[4];
            file.ReadExactly(sizeBytes);
            var headerSize = 4 * sizeof(int) + sizeof(long) + 4 * sizeof(double) + fieldBytes;
            if (BinaryPrimitives.ReadUInt32LittleEndian(sizeBytes) != headerSize + fields.Count * count * sizeof(float))
                throw new InvalidDataException("Incomplete optional archive payload.");
            return new(group, identity, start, columns);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception exception) when (exception is IOException or InvalidDataException or FormatException)
        {
            ReportCorruption(city.Id, year, false, exception);
            return null;
        }
    }

    internal void StoreOptional(City city, int year, OptionalChunk chunk, bool retain)
    {
        var identity = chunk.Dataset;
        if (identity.ProviderId != provider || !ArchiveProviderSpec.For(provider).SupportsOptionalGroup(chunk.Group))
            throw new InvalidDataException($"Optional group {chunk.Group} is not supported for {expectedModel} cache.");
        var baseline = DatasetIdentity.ForProvider(provider, identity.Latitude, identity.Longitude, identity.Elevation);
        if (!chunk.MatchesBase(baseline) || chunk.Columns.Length != OptionalWeather.Fields(chunk.Group).Count ||
            chunk.Columns.Any(column => column.Length != chunk.Columns[0].Length))
            throw new InvalidDataException("Invalid optional archive identity or shape.");
        ValidateHeader(year, chunk.StartUtc, chunk.Columns[0].Length, baseline);
        if (!retain) return;

        lock (writes)
        {
            var directory = CityDirectory(cacheRoot, city.Id);
            if (ReadCity(directory, city.Id) is null && (File.Exists(RetiredPath(city.Id)) ||
                ReadCity(CityDirectory(legacyRoot, city.Id), city.Id) is null)) return;
            Directory.CreateDirectory(directory);
            WriteAtomically(OptionalPath(city.Id, year, chunk.Group), file =>
            {
                using var gzip = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true);
                using var writer = new BinaryWriter(gzip);
                writer.Write(OptionalFormat);
                writer.Write((int)chunk.Group);
                writer.Write(chunk.StartUtc);
                writer.Write(chunk.Columns[0].Length);
                writer.Write(identity.Latitude);
                writer.Write(identity.Longitude);
                writer.Write(identity.Elevation);
                writer.Write(identity.Provider);
                writer.Write(identity.Model);
                writer.Write(identity.VariablesAndUnits);
                writer.Write(identity.ResolutionDegrees);
                writer.Write(identity.Schema);
                foreach (var column in chunk.Columns)
                    foreach (var value in column) writer.Write(value);
            });
        }
    }
}
