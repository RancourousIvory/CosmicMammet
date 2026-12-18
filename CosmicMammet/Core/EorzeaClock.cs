using System;
using System.Linq;

namespace CosmicMammet.Core;

/// <summary>When a timed or weather mission is on offer.</summary>
public readonly record struct Opening(DateTime StartUtc, DateTime EndUtc)
{
    public bool OpenAt(DateTime now) => now >= StartUtc && now < EndUtc;
}

/// <summary>Eorzea time and the zone weather, both fixed functions of the real clock.</summary>
public static class EorzeaClock
{
    public const int SecondsPerHour = 175;
    public const int SecondsPerDay = 24 * SecondsPerHour;
    private const int SecondsPerWeather = 8 * SecondsPerHour;

    public static double Hour(DateTime utc) => Unix(utc) % SecondsPerDay / (double)SecondsPerHour;

    /// <summary>The 0-99 roll the game compares with the zone's weather chances.</summary>
    public static int WeatherRoll(long unix)
    {
        var bell = unix / SecondsPerHour;
        var increment = (uint)((bell + 8 - bell % 8) % 24);
        var b = (uint)(unix / SecondsPerDay) * 100 + increment;
        var step1 = (b << 11) ^ b;
        var step2 = (step1 >> 8) ^ step1;
        return (int)(step2 % 100);
    }

    public static uint Weather(PlanetInfo planet, long unix)
    {
        var roll = WeatherRoll(unix);
        var sum = 0;
        foreach (var w in planet.Weather)
            if (roll < (sum += w.Chance))
                return w.Id;
        return planet.Weather.LastOrDefault()?.Id ?? 0;
    }

    /// <summary>The window that's open now, or the next one. Null for missions without one, or none within two days.</summary>
    public static Opening? Next(Mission m, PlanetInfo planet, DateTime nowUtc)
    {
        var now = Unix(nowUtc);
        if (m.Kind == MissionKind.Timed)
        {
            var day = now - now % SecondsPerDay;
            var start = day + m.StartHour * SecondsPerHour;
            var end = day + m.EndHour * SecondsPerHour;
            if (now >= end)
                (start, end) = (start + SecondsPerDay, end + SecondsPerDay);
            return new Opening(Utc(start), Utc(end));
        }
        if (m.Kind != MissionKind.Weather)
            return null;
        var limit = now + 2 * 86400;
        for (var t = now - now % SecondsPerWeather; t < limit; t += SecondsPerWeather)
        {
            if (Weather(planet, t) != m.Weather)
                continue;
            var until = t + SecondsPerWeather;
            while (until < limit && Weather(planet, until) == m.Weather)
                until += SecondsPerWeather;
            return new Opening(Utc(t), Utc(until));
        }
        return null;
    }

    private static long Unix(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();
    private static DateTime Utc(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
}
