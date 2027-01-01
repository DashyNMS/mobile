#if IOS
using UIKit;
#endif

namespace DashyNMS.Mobile.Controls;

/// <summary>
/// For an entry or editor holding a template, SQL or a pattern (#844, #845): typed
/// quotes and dashes stay as they are. iOS otherwise curls them, and LibreNMS
/// then can't read what was typed.
/// </summary>
public static class CodeInput
{
    public static readonly BindableProperty EnabledProperty = BindableProperty.CreateAttached(
        "Enabled", typeof(bool), typeof(CodeInput), false, propertyChanged: OnEnabledChanged);

    public static bool GetEnabled(BindableObject view) => (bool)view.GetValue(EnabledProperty);

    public static void SetEnabled(BindableObject view, bool value) => view.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (newValue is not true || bindable is not InputView input)
        {
            return;
        }

        input.Keyboard = Keyboard.Plain;
        input.IsSpellCheckEnabled = false;
        input.IsTextPredictionEnabled = false;
        input.HandlerChanged += (_, _) => Apply(input);
        Apply(input);
    }

    private static void Apply(InputView input)
    {
#if IOS
        switch (input.Handler?.PlatformView)
        {
            case UITextView text:
                text.SmartQuotesType = UITextSmartQuotesType.No;
                text.SmartDashesType = UITextSmartDashesType.No;
                text.SmartInsertDeleteType = UITextSmartInsertDeleteType.No;
                break;
            case UITextField field:
                field.SmartQuotesType = UITextSmartQuotesType.No;
                field.SmartDashesType = UITextSmartDashesType.No;
                field.SmartInsertDeleteType = UITextSmartInsertDeleteType.No;
                break;
        }
#endif
    }
}
