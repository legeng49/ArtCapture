using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.Linq;

namespace ArtCapture
{
    // A commissioned installation, not a firmware-to-product lookup table.
    static class StationProfile
    {
        internal static string Match(ProbeResult probe, string resource, uint driver, uint firmware)
        {
            if (probe == null || probe.Present8586Ids.Count < 4 || probe.Present8586Ids.Count > 5 ||
                driver == 0 || driver == uint.MaxValue || firmware == 0 || firmware == uint.MaxValue) return null;
            try
            {
                var settings = ConfigurationManager.OpenExeConfiguration(typeof(StationProfile).Assembly.Location).AppSettings.Settings;
                var station = settings["Station.PciInstances"];
                var card = settings["Station." + resource];
                if (station == null || card == null) return null;
                var known = new HashSet<string>(station.Value.Split('|'), StringComparer.OrdinalIgnoreCase);
                if (!known.IsSupersetOf(probe.Present8586Ids)) return null;
                var fields = card.Value.Split('|');
                if (fields.Length != 3 || fields[1] != driver.ToString(CultureInfo.InvariantCulture) ||
                    fields[2] != firmware.ToString(CultureInfo.InvariantCulture)) return null;
                string revision;
                if (fields[0] == "PXIe8586") revision = @"&REV_00\";
                else if (fields[0] == "PXIe8586-D0") revision = @"&REV_D0\";
                else return null;
                return probe.Present8586Ids.Any(id => id.IndexOf(revision, StringComparison.OrdinalIgnoreCase) >= 0)
                    ? fields[0] : null;
            }
            catch (ConfigurationErrorsException) { return null; }
        }
    }
}
