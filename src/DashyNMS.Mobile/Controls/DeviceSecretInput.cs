namespace DashyNMS.Mobile.Controls;

/// <summary>
/// Hides an entry holding a device's SNMP credentials (#843) like a password, without the
/// phone's password manager offering to save them: they're not to be kept once sent. Bind
/// <c>Text</c> here instead of the entry's own. DashyNMS's sign-in fields don't use it, so
/// those can still be saved.
/// </summary>
public static class DeviceSecretInput
{
    public static readonly BindableProperty TextProperty = BindableProperty.CreateAttached(
        "Text", typeof(string), typeof(DeviceSecretInput), null, BindingMode.TwoWay, propertyChanged: OnTextChanged);

    private static readonly BindableProperty StateProperty = BindableProperty.CreateAttached(
        "State", typeof(Secret), typeof(DeviceSecretInput), null);

    public static string? GetText(BindableObject view) => (string?)view.GetValue(TextProperty);

    public static void SetText(BindableObject view, string? value) => view.SetValue(TextProperty, value);

    private static void OnTextChanged(BindableObject bindable, object? oldValue, object? newValue)
    {
        if (bindable is not Entry entry)
        {
            return;
        }

        if (entry.GetValue(StateProperty) is not Secret secret)
        {
            entry.SetValue(StateProperty, secret = new Secret(entry));
        }

        secret.Show();
    }

    /// <summary>
    /// iOS looks for a name and a password in any page that's closing or covered, whatever the
    /// fields' content types say. So the entry is empty while its page is away, and only the
    /// bound text has the secret; it's filled in again if the page comes back.
    /// </summary>
    private sealed class Secret
    {
        private readonly Entry _entry;
        private Page? _page;
        private bool _away;

        public Secret(Entry entry)
        {
            _entry = entry;
            entry.IsPassword = true;
            entry.TextChanged += (_, e) =>
            {
                if (!_away)
                {
                    SetText(entry, e.NewTextValue);
                }
            };
            entry.Loaded += (_, _) => Watch();
#if ANDROID
            entry.HandlerChanged += (_, _) =>
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(26) && entry.Handler?.PlatformView is Android.Views.View field)
                {
                    field.ImportantForAutofill = Android.Views.ImportantForAutofill.NoExcludeDescendants;
                }
            };
#endif
        }

        public void Show()
        {
            var text = _away ? string.Empty : GetText(_entry) ?? string.Empty;
            if ((_entry.Text ?? string.Empty) != text)
            {
                _entry.Text = text;
            }
        }

        private void Watch()
        {
            Element? parent = _entry;
            while (parent is not null and not Page)
            {
                parent = parent.Parent;
            }

            if (parent is not Page page || ReferenceEquals(_page, page))
            {
                return;
            }

            _page = page;
            page.NavigatingFrom += (_, _) => Leave();
            page.Disappearing += (_, _) => Leave();
            page.Appearing += (_, _) => Return();
            // Back to its tab, the last word is this rather than Appearing.
            page.NavigatedTo += (_, _) => Return();
        }

        private void Leave()
        {
            _away = true;
            Show();
        }

        private void Return()
        {
            _away = false;
            Show();
        }
    }
}
