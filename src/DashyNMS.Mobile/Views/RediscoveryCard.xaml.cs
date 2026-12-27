using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;

namespace DashyNMS.Mobile.Views;

/// <summary>
/// What became of asking LibreNMS to rediscover a device (#820), under the
/// header of Device Details and of each of its sections. It slides in from the
/// left as the page beneath moves down, and away to the right as it moves back.
/// </summary>
/// <remarks>
/// It finds the app's <see cref="DeviceRediscoveries"/> itself, so a page only
/// says which device it shows. The app outlives the page, so it listens only
/// while on screen and catches up when it's shown again.
/// </remarks>
public partial class RediscoveryCard : ContentView
{
	private const string Motion = "Rediscovery";

	/// <summary>Slower than a toast: the card and the page both move, one after the other.</summary>
	private const uint MotionLength = 320;

	/// <summary>Wide enough for Refresh details beside the words, where a landscape phone has no height for it beneath.</summary>
	private const double WideWidth = 520;

	public static readonly BindableProperty RefreshCommandProperty = BindableProperty.Create(
		nameof(RefreshCommand), typeof(IAsyncRelayCommand), typeof(RediscoveryCard),
		propertyChanged: (view, old, value) => ((RediscoveryCard)view).CommandChanged(old as IAsyncRelayCommand, value as IAsyncRelayCommand));

	/// <summary>False on a page whose own refresh doesn't read the device again, such as vulnerabilities.</summary>
	public static readonly BindableProperty CanRefreshProperty = BindableProperty.Create(
		nameof(CanRefresh), typeof(bool), typeof(RediscoveryCard), true,
		propertyChanged: (view, _, _) => ((RediscoveryCard)view).Apply(animate: true));

	/// <summary>The spacing of the stack it's in, which appears and goes all at once unless the card takes it up.</summary>
	public static readonly BindableProperty StackSpacingProperty = BindableProperty.Create(
		nameof(StackSpacing), typeof(double), typeof(RediscoveryCard), 0d);

	private DeviceRediscoveries? _all;
	private DeviceRediscovery? _rediscovery;
	private ViewModelBase? _page;
	private int _deviceId;
	private bool _shown;

	public RediscoveryCard()
	{
		InitializeComponent();
		var shapes = new Microsoft.Maui.Controls.Shapes.PathGeometryConverter();
		WaitingIcon.Data = (Microsoft.Maui.Controls.Shapes.Geometry?)shapes.ConvertFromInvariantString(Icons.Rediscover);
		FinishedIcon.Data = (Microsoft.Maui.Controls.Shapes.Geometry?)shapes.ConvertFromInvariantString(Icons.Tick);
		DismissButton.Command = new Command(() => _rediscovery?.Dismiss());
		Loaded += (_, _) =>
		{
			_all ??= Handler?.MauiContext?.Services.GetService<DeviceRediscoveries>();
			Listen();
		};
		Unloaded += (_, _) => StopListening();
		SizeChanged += (_, _) => FitButton();
	}

	/// <summary>The page's own reload.</summary>
	public IAsyncRelayCommand? RefreshCommand
	{
		get => (IAsyncRelayCommand?)GetValue(RefreshCommandProperty);
		set => SetValue(RefreshCommandProperty, value);
	}

	public bool CanRefresh
	{
		get => (bool)GetValue(CanRefreshProperty);
		set => SetValue(CanRefreshProperty, value);
	}

	public double StackSpacing
	{
		get => (double)GetValue(StackSpacingProperty);
		set => SetValue(StackSpacingProperty, value);
	}

	/// <summary>Shows <paramref name="deviceId"/>'s rediscovery; null for a page about no one device.</summary>
	public void Follow(int? deviceId)
	{
		if ((deviceId ?? 0) == _deviceId)
		{
			return;
		}

		StopListening();
		_deviceId = deviceId ?? 0;
		Listen();
	}

	/// <summary>The device a page was opened for, from its route's parameters.</summary>
	public void Follow(IDictionary<string, object> query) =>
		Follow(query.TryGetValue(Routes.DeviceIdParameter, out var id) && id is int deviceId ? deviceId : null);

	private void Listen()
	{
		if (_all is null || !IsLoaded)
		{
			return;
		}

		StopListening();
		_page = BindingContext as ViewModelBase;
		if (_page is not null)
		{
			_page.PropertyChanged += OnPageChanged;
		}

		OnCanRefreshChanged(this, EventArgs.Empty);
		if (_deviceId > 0)
		{
			_rediscovery = _all.For(_deviceId);
			_rediscovery.PropertyChanged += OnRediscoveryChanged;
		}

		// Already asked for when the page opened: it's simply there.
		Apply(animate: false);
	}

	protected override void OnBindingContextChanged()
	{
		base.OnBindingContextChanged();
		Listen();
	}

	private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(ViewModelBase.IsBusy))
		{
			OnCanRefreshChanged(this, EventArgs.Empty);
		}
	}

	private void StopListening()
	{
		if (_page is not null)
		{
			_page.PropertyChanged -= OnPageChanged;
			_page = null;
		}

		if (_rediscovery is not null)
		{
			_rediscovery.PropertyChanged -= OnRediscoveryChanged;
			_rediscovery = null;
		}
	}

	private void OnRediscoveryChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.Dispatch(() =>
	{
		if (ReferenceEquals(sender, _rediscovery))
		{
			Apply(animate: true);
		}
	});

	private void Apply(bool animate)
	{
		var visible = _rediscovery?.IsVisible == true;
		animate &= !ReducedMotion.IsOn && IsLoaded;
		if (visible)
		{
			var from = _shown && IsVisible ? Height : 0;
			WriteWords(_rediscovery!);
			if (_rediscovery!.TakeAnnouncement() is { } announcement)
			{
				SemanticScreenReader.Default.Announce(announcement);
			}

			if (!_shown)
			{
				_shown = true;
				Move(showing: true, animate);
			}
			else
			{
				Grow(from, animate);
			}
		}
		else if (_shown)
		{
			// The words stay as they were while the card leaves.
			_shown = false;
			Move(showing: false, animate);
		}
	}

	private void WriteWords(DeviceRediscovery rediscovery)
	{
		TitleLabel.Text = rediscovery.Title;
		DetailLabel.Text = rediscovery.Detail;
		SemanticProperties.SetDescription(Words, $"{rediscovery.Title}. {rediscovery.Detail}");
		WaitingIcon.IsVisible = rediscovery.IsWaiting;
		FinishedIcon.IsVisible = rediscovery.IsFinished;
		RefreshButton.IsVisible = rediscovery.IsFinished && CanRefresh;
		OnCanRefreshChanged(this, EventArgs.Empty);
		FitButton();
	}

	/// <summary>In: the page makes room, then the card arrives from the left. Out: it leaves to the right, then the page closes up.</summary>
	private void Move(bool showing, bool animate)
	{
		this.AbortAnimation(Motion);
		IsVisible = true;
		if (!animate)
		{
			Rest();
			return;
		}

		var height = FullHeight();
		var startHeight = showing ? 0 : Height > 0 ? Height : height;
		var endHeight = showing ? height : 0;
		var width = AcrossPage();
		var startX = showing ? -width : Card.TranslationX;
		var endX = showing ? 0 : width;
		Place(startHeight, height, startX);
		this.Animate(Motion, progress =>
		{
			var room = showing ? Part(progress, 0, 0.6) : Part(progress, 0.4, 1);
			var slide = showing ? Part(progress, 0.2, 1) : Part(progress, 0, 0.7);
			Place(startHeight + (endHeight - startHeight) * room, height, startX + (endX - startX) * slide);
		}, length: MotionLength, easing: Easing.Linear, finished: (_, cancelled) =>
		{
			if (!cancelled)
			{
				Rest();
			}
		});

		double Part(double progress, double from, double to)
		{
			var part = Math.Clamp((progress - from) / (to - from), 0, 1);
			return (showing ? Easing.CubicOut : Easing.CubicIn).Ease(part);
		}
	}

	/// <summary>Still there, with more or less to say: the page moves by the difference.</summary>
	private void Grow(double from, bool animate)
	{
		var to = FullHeight();
		if (!animate || from <= 0 || Math.Abs(to - from) < 1)
		{
			// Its arrival is still running and ends at the right height by itself.
			if (!this.AnimationIsRunning(Motion))
			{
				Rest();
			}

			return;
		}

		this.AbortAnimation(Motion);
		Place(from, to, 0);
		this.Animate(Motion, progress => Place(from + (to - from) * progress, to, 0), length: 220, easing: Easing.CubicOut,
			finished: (_, cancelled) =>
			{
				if (!cancelled)
				{
					Rest();
				}
			});
	}

	private void Place(double height, double full, double x)
	{
		HeightRequest = height;
		Card.TranslationX = x;

		// The stack's spacing arrives with the card's room rather than ahead of it.
		var gap = full > 0 ? StackSpacing * (Math.Clamp(height / full, 0, 1) - 1) : 0;
		Margin = new Thickness(0, 0, 0, gap);
	}

	/// <summary>Its natural height, so larger text or a turned phone still fits.</summary>
	private void Rest()
	{
		IsVisible = _shown;
		HeightRequest = -1;
		Card.TranslationX = 0;
		Margin = Thickness.Zero;
	}

	private double FullHeight()
	{
		var held = HeightRequest;
		HeightRequest = -1;
		var width = RoomWidth();
		var height = Measure(width, double.PositiveInfinity).Height;
		HeightRequest = held;
		return height;
	}

	/// <summary>Its own width, or its parent's before it has first been laid out.</summary>
	private double RoomWidth() => Width > 0 ? Width
		: Parent is Layout { Width: > 0 } parent ? parent.Width - parent.Padding.HorizontalThickness
		: double.PositiveInfinity;

	/// <summary>Far enough to be off the page's edge, not just out of its column.</summary>
	private double AcrossPage()
	{
		var width = RoomWidth();
		return (double.IsFinite(width) ? width : 400) + 64;
	}

	/// <summary>Refresh details goes beside the words where there's the width.</summary>
	private void FitButton()
	{
		var width = RoomWidth();
		var wide = double.IsFinite(width) && width - Padding.HorizontalThickness >= WideWidth;
		var column = wide ? 2 : 0;
		if (Grid.GetColumn(RefreshButton) == column && Grid.GetRow(RefreshButton) == (wide ? 0 : 1))
		{
			return;
		}

		Grid.SetRow(RefreshButton, wide ? 0 : 1);
		Grid.SetColumn(RefreshButton, column);
		Grid.SetColumnSpan(RefreshButton, wide ? 1 : 4);
		RefreshButton.Margin = wide ? new Thickness(0, 4) : new Thickness(0, 4, 10, 8);
	}

	private void CommandChanged(IAsyncRelayCommand? old, IAsyncRelayCommand? command)
	{
		if (old is not null)
		{
			old.CanExecuteChanged -= OnCanRefreshChanged;
		}

		if (command is not null)
		{
			command.CanExecuteChanged += OnCanRefreshChanged;
		}

		OnCanRefreshChanged(this, EventArgs.Empty);
	}

	/// <summary>Unavailable while the page is already loading: that load may have started before discovery finished.</summary>
	private void OnCanRefreshChanged(object? sender, EventArgs e) => RefreshButton.IsEnabled = RefreshCommand?.CanExecute(null) == true && _page?.IsBusy != true && _rediscovery?.IsReloading != true;

	private async void OnRefresh(object? sender, EventArgs e)
	{
		if (_rediscovery is { } rediscovery && _page is { } page && RefreshCommand is { } command)
		{
			await rediscovery.RefreshAsync(page, command);
		}
	}
}
