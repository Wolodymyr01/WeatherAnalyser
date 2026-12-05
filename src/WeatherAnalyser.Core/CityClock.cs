using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WeatherAnalyser.Core;

public sealed class CityClock : IDisposable
{
    private readonly SafeCalendar? calendar;
    private readonly TimeZoneInfo? timeZone;

    public CityClock(string id)
    {
        if (OperatingSystem.IsWindows())
        {
            // Validate the IANA identifier first. ICU otherwise accepts unknown IDs as GMT.
            if (!TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out _))
                throw new TimeZoneNotFoundException($"The city time zone '{id}' is unavailable.");

            var status = 0;
            calendar = OpenCalendar(id, id.Length, "en_US", 1, ref status);
            if (status > 0 || calendar.IsInvalid)
            {
                calendar.Dispose();
                throw new InvalidOperationException($"Could not open the city time zone '{id}' (ICU {status}).");
            }
        }
        else
        {
            timeZone = TimeZoneInfo.FindSystemTimeZoneById(id);
        }
    }

    public DateTime LocalTime(long utcSeconds)
    {
        var utc = DateTimeOffset.FromUnixTimeSeconds(utcSeconds);
        if (calendar is null) return TimeZoneInfo.ConvertTime(utc, timeZone!).DateTime;

        var status = 0;
        SetMillis(calendar, utcSeconds * 1000d, ref status);
        // UCalendarDateFields: UCAL_ZONE_OFFSET and UCAL_DST_OFFSET, both in milliseconds.
        var offset = GetField(calendar, 15, ref status) + GetField(calendar, 16, ref status);
        if (status > 0) throw new InvalidOperationException($"Could not convert a weather timestamp (ICU {status}).");
        return DateTime.SpecifyKind(utc.UtcDateTime.AddMilliseconds(offset), DateTimeKind.Unspecified);
    }

    internal int SecondsBeforeLocalDayEnds(long start, DateTime firstDate)
    {
        var lower = 0;
        var upper = 3600;
        while (upper - lower > 1)
        {
            var middle = (upper + lower) / 2;
            if (LocalTime(start + middle).Date == firstDate) lower = middle;
            else upper = middle;
        }
        return upper;
    }

    public void Dispose() => calendar?.Dispose();

    private sealed class SafeCalendar() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle()
        {
            CloseCalendar(handle);
            return true;
        }
    }

    [DllImport("icu.dll", EntryPoint = "ucal_open", CallingConvention = CallingConvention.Cdecl)]
    private static extern SafeCalendar OpenCalendar([MarshalAs(UnmanagedType.LPWStr)] string zone, int length,
        [MarshalAs(UnmanagedType.LPStr)] string locale, int type, ref int status);

    [DllImport("icu.dll", EntryPoint = "ucal_setMillis", CallingConvention = CallingConvention.Cdecl)]
    private static extern void SetMillis(SafeCalendar calendar, double millis, ref int status);

    [DllImport("icu.dll", EntryPoint = "ucal_get", CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetField(SafeCalendar calendar, int field, ref int status);

    [DllImport("icu.dll", EntryPoint = "ucal_close", CallingConvention = CallingConvention.Cdecl)]
    private static extern void CloseCalendar(IntPtr calendar);
}
