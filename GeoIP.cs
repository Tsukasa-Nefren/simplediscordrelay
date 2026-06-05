using MaxMind.Db;
using MaxMind.GeoIP2;
using MaxMind.GeoIP2.Exceptions;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;

namespace SimpleDiscordRelay
{
    public record GeoInfo(string CountryName, string FlagEmoji);
    
    public static class GeoIP
    {
        private static DatabaseReader? _reader;
        private static readonly GeoInfo DefaultGeoInfo = new("Unknown", "\ud83c\udff3\ufe0f");
        private static readonly ConcurrentDictionary<string, GeoInfo> _cache = [];

        public static void Init(string dbPath)
        {
            try
            {
                Dispose();

                if (File.Exists(dbPath))
                {
                    _reader = new DatabaseReader(dbPath);
                    Main.LogInformation("GeoIP database loaded successfully.");
                }
                else
                {
                    Main.LogWarning($"GeoIP database not found at: {dbPath}");
                }
            }
            catch (Exception ex)
            {
                Main.LogError(ex, "Error loading GeoIP database");
            }
        }

        public static GeoInfo GetGeoInfo(string? ipString)
        {
            if (_reader is null || !TryParseIpAddress(ipString, out var ipAddress))
            {
                return DefaultGeoInfo;
            }

            return _cache.GetOrAdd(ipAddress.ToString(), _ => LookupGeoInfo(ipAddress));
        }

        private static GeoInfo LookupGeoInfo(IPAddress ipAddress)
        {
            var reader = _reader;
            if (reader is null) return DefaultGeoInfo;

            try
            {
                var countryResponse = reader.Country(ipAddress);
                if (countryResponse?.Country?.IsoCode != null)
                {
                    string countryName = countryResponse.Country.Name ?? "Unknown";
                    string flagEmoji = IsoToEmoji(countryResponse.Country.IsoCode);
                    return new GeoInfo(countryName, flagEmoji);
                }
            }
            catch (AddressNotFoundException)
            {
                return DefaultGeoInfo;
            }
            catch (Exception ex)
            {
                Main.LogError(ex, $"GeoIP lookup error for {ipAddress}");
            }

            return DefaultGeoInfo;
        }

        private static bool TryParseIpAddress(string? ipString, out IPAddress ipAddress)
        {
            ipAddress = IPAddress.None;
            if (string.IsNullOrWhiteSpace(ipString)) return false;

            string value = ipString.Trim();
            if (IPAddress.TryParse(value, out ipAddress!)) return true;

            if (value.StartsWith('['))
            {
                int bracketEnd = value.IndexOf(']');
                if (bracketEnd > 1 && IPAddress.TryParse(value[1..bracketEnd], out ipAddress!))
                {
                    return true;
                }
            }

            int colonIndex = value.LastIndexOf(':');
            if (colonIndex > 0 && value.IndexOf(':') == colonIndex && IPAddress.TryParse(value[..colonIndex], out ipAddress!))
            {
                return true;
            }

            return false;
        }
        
        private static string IsoToEmoji(string isoCode)
        {
            if (isoCode.Length != 2) return DefaultGeoInfo.FlagEmoji;

            return string.Concat(isoCode.ToUpperInvariant().Select(c => char.ConvertFromUtf32(c + 0x1F1A5)));
        }

        public static void Dispose()
        {
            _reader?.Dispose();
            _reader = null;
            _cache.Clear();
        }
    }
}
