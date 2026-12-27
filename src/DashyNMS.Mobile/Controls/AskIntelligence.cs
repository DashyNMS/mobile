using System.ComponentModel;
using System.Runtime.CompilerServices;
using DashyNMS.Mobile.Intelligence;
using DashyNMS.Mobile.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DashyNMS.Mobile.Controls;

/// <summary>Shared swipe, long-press and screen-reader entry, retaining the row's original connection.</summary>
public static class AskIntelligence
{
    public static readonly BindableProperty EnabledProperty = BindableProperty.CreateAttached("Enabled", typeof(bool), typeof(AskIntelligence), false,
        propertyChanged: (view, _, value) => { if (view is View target && (bool)value) States.GetValue(target, v => new State(v)); });
    public static bool GetEnabled(BindableObject view) => (bool)view.GetValue(EnabledProperty);
    public static void SetEnabled(BindableObject view, bool value) => view.SetValue(EnabledProperty, value);

    /// <summary>A visible button for the same action, shown only while it can be used: for a card with no swipe.</summary>
    public static readonly BindableProperty ButtonProperty = BindableProperty.CreateAttached("Button", typeof(Button), typeof(AskIntelligence), null,
        propertyChanged: (view, _, value) => { if (view is View target && value is Button button) States.GetValue(target, v => new State(v)).Show(button); });
    public static Button? GetButton(BindableObject view) => (Button?)view.GetValue(ButtonProperty);
    public static void SetButton(BindableObject view, Button? value) => view.SetValue(ButtonProperty, value);
    private static readonly ConditionalWeakTable<View, State> States = new();
    private static bool _choosing;

    /// <summary>
    /// Puts <paramref name="subject"/> on the question box, asking first whether it goes in a
    /// new chat or the open one (#821). An empty open chat is the same as a new one, so
    /// nothing is asked then.
    /// </summary>
    /// <param name="draft">A question to put in the box, ready to send.</param>
    public static async Task AskAsync(AskIntelligenceService service, SessionScope scope, IntelligenceSubject subject, string? draft = null)
    {
        // A second tap, or a swipe while the menu is up, would open a menu behind the first.
        if (_choosing || Application.Current?.Windows is not [{ Page: { } page }, ..]) return;
        _choosing = true;
        try
        {
            long? openChat = null;
            if (service.OpenChat is { } title)
            {
                var revision = service.ChatRevision;
                var add = "Add to " + title;
                var choice = await page.DisplayActionSheetAsync("Ask Intelligence about " + subject.Name, "Cancel", null, "New chat", add);
                if (choice != "New chat" && choice != add) return;
                if (choice == add) openChat = revision;
            }
            if (await service.StartAsync(scope, subject, openChat, draft) is { } problem)
                await page.DisplayAlertAsync("Ask Intelligence", problem, "OK");
        }
        finally { _choosing = false; }
    }

    private sealed class State
    {
        private readonly View view;
        private AskIntelligenceService? service;
        private IntelligenceConversationViewModel? conversation;
        private SessionScope? scope;
        private object? row;
        private IntelligenceSubject? subject;
        private readonly SwipeItemView swipe;
        private readonly AccessibilityActions action;
        private bool watching;
        private Button? shown;
        private bool hasOwnLongPress;
#if !IOS
        private Button? entry;
#endif
        private string? originalHint;
        public State(View view)
        {
            this.view = view;
            action = new(view, "Ask Intelligence", () => { _ = AskAsync(); return true; });
            swipe = Tile(new Command(async () => await AskAsync()));
            view.BindingContextChanged += (_, _) => Capture();
            view.Loaded += (_, _) => Attach();
            view.Unloaded += (_, _) => { if (conversation is not null) conversation.PropertyChanged -= Changed;
                if (row is INotifyPropertyChanged notify) notify.PropertyChanged -= RowChanged; watching = false; };
            view.HandlerChanged += (_, _) => Attach();
        }
        /// <summary>Uses <paramref name="button"/> as the visible way in.</summary>
        public void Show(Button button)
        {
            shown = button;
            button.IsVisible = false;
            button.Clicked += async (_, _) => await AskAsync();
            Refresh();
        }

        /// <summary>The same tile as Acknowledge: a plain swipe item cuts its name short on black.</summary>
        private static SwipeItemView Tile(Command ask)
        {
            Color Resource(string key) => (Color)Application.Current!.Resources[key];
            var tile = new Grid
            {
                WidthRequest = 112, BackgroundColor = Resource("PrimaryTextLight"), RowSpacing = 4, Padding = new Thickness(6, 10),
                RowDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)],
            };
            tile.Add(new Microsoft.Maui.Controls.Shapes.Path
            {
                Data = (Microsoft.Maui.Controls.Shapes.Geometry)new Microsoft.Maui.Controls.Shapes.PathGeometryConverter().ConvertFromInvariantString(Icons.Ask)!,
                Stroke = Colors.White, StrokeThickness = 2, WidthRequest = 26, HeightRequest = 26, Aspect = Stretch.Uniform,
                HorizontalOptions = LayoutOptions.Center,
            }, 0, 1);
            tile.Add(new Label { Text = "Ask", TextColor = Colors.White, FontSize = 12, HorizontalOptions = LayoutOptions.Center }, 0, 2);
            var item = new SwipeItemView { Content = tile, Command = ask };
            SemanticProperties.SetDescription(item, "Ask Intelligence");
            return item;
        }

        private void Attach()
        {
            if (view.Handler?.MauiContext?.Services is not { } services) return;
            service = services.GetRequiredService<AskIntelligenceService>();
            conversation = services.GetRequiredService<IntelligenceConversationViewModel>();
            if (!watching) { conversation.PropertyChanged += Changed; watching = true; }
#if !IOS
            if (view is SwipeView host && entry is null && host.Content is { } content)
            {
                entry = new Button { Text = "Ask", MinimumHeightRequest = 48, MinimumWidthRequest = 48,
                    Padding = new Thickness(8, 0), VerticalOptions = LayoutOptions.Center,
                    Style = (Style)Application.Current!.Resources["LinkButton"] };
                SemanticProperties.SetDescription(entry, "Ask Intelligence");
                entry.Clicked += async (_, _) => await AskAsync();
                host.Content = null;
                var rowHost = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], SafeAreaEdges = SafeAreaEdges.None };
                rowHost.Add(content, 0, 0); rowHost.Add(entry, 1, 0);
                host.Content = rowHost;
            }
#endif
            originalHint ??= SemanticProperties.GetHint(view) ?? "";
            Capture();
            if (row is INotifyPropertyChanged notify) { notify.PropertyChanged -= RowChanged; notify.PropertyChanged += RowChanged; }
            // Keep existing hold-to-select behaviour; its row still offers the swipe and rotor action.
#if IOS
            // A row covered by its own button would open as well when the swipe ends over it.
            if (view is SwipeView && view.Handler.PlatformView is UIKit.UIView { GestureRecognizers: { } gestures })
                foreach (var pan in gestures.OfType<UIKit.UIPanGestureRecognizer>()) pan.CancelsTouchesInView = true;
            var holdTarget = view is SwipeView swipeHost && swipeHost.Content is { } body ? body : view;
            if (!hasOwnLongPress)
            {
                if (LongPress.GetCommand(view) is null && LongPress.GetCommand(holdTarget) is null)
                {
                    LongPress.SetCommand(holdTarget, new Command(async () => await AskAsync(), CanAsk));
                    hasOwnLongPress = true;
                }
            }
#else
            if (view is not SwipeView && LongPress.GetCommand(view) is null)
            {
                LongPress.SetCommand(view, new Command(async () => await AskAsync(), CanAsk));
                hasOwnLongPress = true;
            }
#endif
        }
        private void Capture()
        {
            if (service is null) return;
            if (!ReferenceEquals(row, view.BindingContext))
            {
                if (row is INotifyPropertyChanged old) old.PropertyChanged -= RowChanged;
                row = view.BindingContext;
                if (row is INotifyPropertyChanged current) current.PropertyChanged += RowChanged;
                scope = service?.CaptureScope();
                subject = IntelligenceObjectTargets.Subject(row);
            }
            Refresh();
        }

        /// <summary>
        /// A page's own view model comes to show something else, perhaps from another
        /// server; a row that only changed its text keeps the connection it came from.
        /// </summary>
        private void RowChanged(object? sender, PropertyChangedEventArgs e)
        {
            var now = IntelligenceObjectTargets.Subject(row);
            if (now?.Target != subject?.Target || now?.Kind != subject?.Kind) scope = service?.CaptureScope();
            subject = now;
            Refresh();
        }
        private void Changed(object? sender, PropertyChangedEventArgs e) => Refresh();
        private bool CanAsk() => service?.IsAvailable == true && scope is { } captured && service.IsCurrent(captured) && service.CanAskAbout(subject);
        private void Refresh()
        {
            var enabled = CanAsk();
            action.Refresh(enabled);
            if (shown is not null) shown.IsVisible = enabled;
#if !IOS
            if (entry is not null) entry.IsVisible = enabled;
#endif
            if (originalHint is not null)
            {
#if IOS
                // Never set SemanticProperties.Hint on a container view (SwipeView,
                // ContentView, Border, Layout) on iOS: MAUI marks any container with
                // a semantic hint as IsAccessibilityElement = true, which turns the
                // entire view into an unnamed opaque element and hides child labels
                // and buttons from VoiceOver. Child views already receive the
                // VoiceOver "Ask Intelligence" custom rotor action via AccessibilityActions.
                if (view is SwipeView or ContentView or Border or Layout)
                {
                    if (view.Handler?.PlatformView is UIKit.UIView containerNative)
                        containerNative.IsAccessibilityElement = false;
                }
                else
                {
                    var hintSuffix = hasOwnLongPress ? " Touch and hold to Ask Intelligence." : "";
                    SemanticProperties.SetHint(view, originalHint + (enabled ? hintSuffix : ""));
                }
#else
                var hintSuffix = view is SwipeView
                    ? " Swipe for Ask Intelligence, or use Ask."
                    : (hasOwnLongPress ? " Touch and hold to Ask Intelligence." : "");
                SemanticProperties.SetHint(view, originalHint + (enabled ? hintSuffix : ""));
#endif
            }
            if (view is SwipeView host)
            {
                if (enabled && !host.RightItems.Contains(swipe)) host.RightItems.Add(swipe);
                if (!enabled) host.RightItems.Remove(swipe);
            }
        }
        private async Task AskAsync()
        {
            if (!CanAsk() || scope is not { } captured || subject is not { } about) return;
            await AskIntelligence.AskAsync(service!, captured, about);
        }
    }
}
