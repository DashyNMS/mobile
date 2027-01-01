namespace DashyNMS.Mobile.Controls;

/// <summary>
/// The cards that rise from the foot of a list - the bulk bar, and the filter
/// cards - and the list fading back behind them. Devices, Alerts and Backups
/// share it, so they move alike.
/// </summary>
internal static class FootCards
{
    /// <summary>How far the list fades back behind a filter card - the Network map dims to 0.3.</summary>
    public const double DimmedTo = 0.7;

    /// <summary>How long the cards take to slide, and the list to dim.</summary>
    private const uint Duration = 250;

    /// <summary>
    /// Slides <paramref name="card"/> up from the foot of the screen, or back
    /// down out of sight - then <paramref name="then"/>. At once with Reduce Motion.
    /// </summary>
    public static void Slide(View card, bool show, Action? then = null)
    {
        const string name = "CardSlide";
        double Travel() => (card.Height > 0 ? card.Height : 240) + card.Margin.Bottom + 8;

        // Already up, or already gone: nothing to move.
        if (show == card.IsVisible && !card.AnimationIsRunning(name) && card.TranslationY == 0)
        {
            then?.Invoke();
            return;
        }

        card.AbortAnimation(name);
        if (ReducedMotion.IsOn || (!show && !card.IsVisible))
        {
            card.IsVisible = show;
            card.TranslationY = 0;
            card.Opacity = 1;
            then?.Invoke();
            return;
        }

        if (show && !card.IsVisible)
        {
            // Out of sight before it shows, or it flashes in place first.
            card.Opacity = 0;
            card.TranslationY = Travel();
            card.IsVisible = true;
        }

        // Once laid out, so it knows how far it has to come.
        card.Dispatcher.Dispatch(() =>
        {
            var fromY = show && card.Opacity == 0 ? Travel() : card.TranslationY;
            var fromOpacity = card.Opacity;
            var toY = show ? 0 : Travel();
            var toOpacity = show ? 1.0 : 0;
            card.Animate(
                name,
                v =>
                {
                    card.TranslationY = fromY + ((toY - fromY) * v);
                    card.Opacity = fromOpacity + ((toOpacity - fromOpacity) * v);
                },
                length: Duration,
                easing: show ? Easing.CubicOut : Easing.CubicIn,
                finished: (_, cancelled) =>
                {
                    if (cancelled)
                    {
                        return;
                    }

                    if (!show)
                    {
                        card.IsVisible = false;
                        card.TranslationY = 0;
                        card.Opacity = 1;
                    }

                    then?.Invoke();
                });
        });
    }

    /// <summary>
    /// Fades in <paramref name="behind"/>, which covers the list, and takes it
    /// away the same way, rather than all at once.
    /// </summary>
    public static void Dim(View behind, bool dimmed)
    {
        const string name = "ListDim";
        behind.AbortAnimation(name);
        var from = behind.IsVisible ? behind.Opacity : 0;
        var to = dimmed ? DimmedTo : 0;
        if (dimmed)
        {
            behind.Opacity = from;
            behind.IsVisible = true;
        }

        if (ReducedMotion.IsOn || from == to)
        {
            behind.Opacity = to;
            behind.IsVisible = dimmed;
            return;
        }

        behind.Animate(
            name,
            v => behind.Opacity = from + ((to - from) * v),
            length: Duration,
            easing: Easing.CubicInOut,
            finished: (_, cancelled) =>
            {
                if (!cancelled && !dimmed)
                {
                    behind.IsVisible = false;
                }
            });
    }
}
