using System.Globalization;
using LocalSearch.Core.Model;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;

namespace LocalSearch.Indexing.Extract;

/// <summary>EXIF facts (date taken, camera, GPS, orientation) via MetadataExtractor. Never throws.</summary>
public static class ImageFactsReader
{
    public static ImageFacts Read(byte[] data)
    {
        try
        {
            using var ms = new MemoryStream(data, writable: false);
            var dirs = ImageMetadataReader.ReadMetadata(ms);
            var ifd0 = dirs.OfType<ExifIfd0Directory>().FirstOrDefault();
            var sub = dirs.OfType<ExifSubIfdDirectory>().FirstOrDefault();
            var gps = dirs.OfType<GpsDirectory>().FirstOrDefault();

            long? taken = null;
            if (sub is not null && (sub.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var dt) || sub.TryGetDateTime(ExifDirectoryBase.TagDateTimeDigitized, out dt)))
            {
                taken = ToUnixMs(dt);
            }
            else if (ifd0 is not null && ifd0.TryGetDateTime(ExifDirectoryBase.TagDateTime, out var dt0))
            {
                taken = ToUnixMs(dt0);
            }

            string? camera = null;
            if (ifd0 is not null)
            {
                var make = ifd0.GetDescription(ExifDirectoryBase.TagMake)?.Trim();
                var model = ifd0.GetDescription(ExifDirectoryBase.TagModel)?.Trim();
                camera = model is null ? make : make is null || model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ? model : $"{make} {model}";
            }

            var lens = sub?.GetDescription(ExifDirectoryBase.TagLensModel)?.Trim();
            double? lat = null, lon = null;
            if (gps?.TryGetGeoLocation(out var loc) == true && !loc.IsZero)
            {
                lat = Math.Round(loc.Latitude, 6);
                lon = Math.Round(loc.Longitude, 6);
            }

            int? orientation = ifd0 is not null && ifd0.TryGetInt32(ExifDirectoryBase.TagOrientation, out var o) ? o : null;
            return new ImageFacts(null, null, taken, Clean(camera), Clean(lens), lat, lon, orientation);
        }
        catch (Exception ex) when (ex is ImageProcessingException or IOException or ArgumentException or InvalidOperationException or IndexOutOfRangeException or FormatException or OverflowException)
        {
            return new ImageFacts(null, null, null, null, null, null, null, null);
        }
    }

    private static long? ToUnixMs(DateTime dt)
    {
        if (dt.Year < 1980 || dt > DateTime.Now.AddDays(2))
        {
            return null;
        }

        // EXIF times are local wall-clock time without zone.
        return new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Local)).ToUnixTimeMilliseconds();
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim('\0', ' ').ToString(CultureInfo.InvariantCulture);
}
