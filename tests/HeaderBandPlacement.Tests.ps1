$ErrorActionPreference = 'Stop'
$main = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\AppShelf.cs'))
$geometry = [regex]::Match($main, '(?s)// BEGIN HEADER BAND GEOMETRY\s*(.*?)\s*// END HEADER BAND GEOMETRY')
if (!$geometry.Success) { throw 'Production header geometry markers not found.' }
$source = 'using System; using System.Collections.Generic; namespace AppShelf {' + $geometry.Groups[1].Value + '}'
$probe = @"
namespace AppShelf {
public static class HeaderBandPlacementProbe
{
    private static HeaderBandRect R(double x, double y, double w, double h)
    { return new HeaderBandRect(x, y, w, h); }

    private static void Check(bool condition, string label)
    { if (!condition) throw new Exception(label); }

    public static void Run()
    {
        foreach (double dpi in new[] { 1.0, 1.25, 1.5, 2.0 })
        {
            // Callers provide DIP bounds after transforming live visuals.
            // Include fractional measured edges as at a non-integer pixel scale.
            double left = Math.Ceiling(221.1 * dpi) / dpi;
            double reserve = Math.Floor(670.7 * dpi) / dpi;
            var header = R(left, 10, 960 - left, 35);
            var reserved = R(reserve, 10, 290, 35);
            var viewport = R(18, 0, 990, 610);
            var empty = new HeaderBandRect[0];
            double requested = reserve - 250;
            var good = HeaderBandPlacement.TryPlace(true, false, header, reserved, viewport,
                requested, 12, 250, 110, empty);
            Check(good.HasValue && good.Value.X == requested && good.Value.Bottom == 122,
                "Explicit group must fit whole card, including descent into body");
            Check(!HeaderBandPlacement.TryPlace(false, true, header, reserved, viewport,
                requested, 12, 250, 110, empty).HasValue, "Existing body position must never become top intent");
            Check(!HeaderBandPlacement.TryPlace(true, false, header, reserved, viewport,
                requested + 1, 12, 250, 110, empty).HasValue, "Search reservation is a whole-width obstacle");
            Check(!HeaderBandPlacement.TryPlace(true, false, header, reserved, viewport,
                left - 1, 12, 250, 110, empty).HasValue, "Do not snap a fresh drag over the left commands");
            Check(!HeaderBandPlacement.TryPlace(true, false, header, reserved, viewport,
                requested, 46, 250, 110, empty).HasValue, "Start must be in the header band");
            Check(!HeaderBandPlacement.TryPlace(true, false, header, reserved, viewport,
                requested, 12, 250, 110, new[] { R(requested + 1, 80, 15, 30) }).HasValue,
                "A body collision must reject the top placement");
            Check(HeaderBandPlacement.TryPlace(true, false, header, reserved, viewport,
                requested, 12, 250, 110, new[] { R(requested + 1, 122, 15, 30) }).HasValue,
                "Touching edges do not collide");
            var narrowed = R(reserve - 90, 10, 290, 35);
            var restored = HeaderBandPlacement.TryPlace(true, true, header, narrowed, viewport,
                requested, 12, 250, 110, empty);
            Check(restored.HasValue && Math.Abs(restored.Value.X - (requested - 90)) < 0.00001,
                "Previously explicit intent reflows left as the right reservation moves");
            Check(!HeaderBandPlacement.TryPlace(true, true, header, R(left + 100, 10, 100, 35), viewport,
                requested, 12, 250, 110, empty).HasValue, "If the group no longer fits, fall back to body");
            var again = HeaderBandPlacement.TryPlace(true, true, header, reserved, viewport,
                requested, 12, 250, 110, empty);
            Check(again.HasValue && again.Value.X == requested, "Enlarging restores original preferred left");
            Check(!HeaderBandPlacement.TryPlace(true, true, header, reserved, viewport,
                requested, 12, 250, Double.NaN, empty).HasValue, "Malformed dimensions fail closed");
        }
    }
}}
"@
Add-Type -TypeDefinition ($source + [Environment]::NewLine + $probe)
[AppShelf.HeaderBandPlacementProbe]::Run()
Write-Output 'PASS header band whole-card placement, live bounds, body collision, width fallback and DPI edges'
