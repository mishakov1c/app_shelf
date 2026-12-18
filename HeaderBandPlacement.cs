using System;
using System.Collections.Generic;

namespace AppShelf
{
    // Pure DIP geometry. Callers take live transformed bounds once per layout
    // pass; this policy never rewrites saved canvas preferences or body cards.
    internal struct HeaderBandRect
    {
        internal readonly double X, Y, Width, Height;
        internal HeaderBandRect(double x, double y, double width, double height)
        { X = x; Y = y; Width = width; Height = height; }
        internal double Right { get { return X + Width; } }
        internal double Bottom { get { return Y + Height; } }
        internal bool IsValid
        {
            get
            {
                return Finite(X) && Finite(Y) && Width > 0 && Height > 0 &&
                    Finite(Right) && Finite(Bottom) && Right > X && Bottom > Y;
            }
        }

        internal static bool Finite(double value)
        { return !Double.IsNaN(value) && !Double.IsInfinity(value); }

        internal bool Intersects(HeaderBandRect other)
        { return X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y; }
    }

    internal static class HeaderBandPlacement
    {
        internal static HeaderBandRect? TryPlace(bool explicitTopIntent, bool restoreIntent,
            HeaderBandRect headerMiddle, HeaderBandRect searchReservation, HeaderBandRect canvasViewport,
            double requestedLeft, double requestedTop, double width, double height,
            IEnumerable<HeaderBandRect> occupied)
        {
            if (!explicitTopIntent || !headerMiddle.IsValid || !searchReservation.IsValid ||
                !canvasViewport.IsValid || !HeaderBandRect.Finite(requestedLeft) ||
                !HeaderBandRect.Finite(requestedTop)) return null;

            // The middle visual starts AFTER the left command islands. Use the
            // measured reservation, never the editor (which can be collapsed).
            double left = Math.Max(headerMiddle.X, canvasViewport.X);
            double right = Math.Min(Math.Min(headerMiddle.Right, searchReservation.X), canvasViewport.Right);
            double top = Math.Max(headerMiddle.Y, canvasViewport.Y);
            double bottom = Math.Min(headerMiddle.Bottom, canvasViewport.Bottom);
            if (right <= left || bottom <= top || width > right - left) return null;
            if (requestedTop < top || requestedTop >= bottom) return null;

            // Existing explicit intent may slide left/right as the window
            // changes width. A fresh drag outside the lane is rejected instead
            // of jumping unexpectedly. Any collision falls back to the body.
            double x = restoreIntent ? Math.Max(left, Math.Min(requestedLeft, right - width)) : requestedLeft;
            var candidate = new HeaderBandRect(x, requestedTop, width, height);
            if (!candidate.IsValid || x < left || candidate.Right > right ||
                candidate.Bottom > canvasViewport.Bottom) return null;
            if (occupied != null)
                foreach (HeaderBandRect other in occupied)
                    if (!other.IsValid || candidate.Intersects(other)) return null;
            return candidate;
        }
    }
}
