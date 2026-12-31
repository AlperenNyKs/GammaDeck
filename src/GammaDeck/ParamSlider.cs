using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace GammaDeck;

/// <summary>
/// Label + reset button (when modified) + numeric value + slider row. A notch marks the default and the
/// accent fill runs from it to the current value. Double-click the label or right-click to reset; type into the value to set it.
/// </summary>
internal sealed class ParamSlider : UserControl
{
    private const double ThumbWidth = 14;

    private readonly Slider _slider;
    private readonly TextBox _valueBox;
    private readonly Rectangle _fill;
    private readonly Border _track;
    private readonly Rectangle _notch;
    private readonly Canvas _canvas;
    private readonly Button _reset;
    private readonly Func<double, string> _format;
    private readonly Grid _root;
    private readonly Grid _sliderGrid;
    private readonly StackPanel _labels;
    private bool _compact;
    private bool _silent;

    public double Default { get; }
    public bool IsModified => Math.Abs(_slider.Value - Default) >= 1e-6;

    /// <summary>Raised when the user changes the value (not when set from code).</summary>
    public event Action<double>? ValueChanged;

    public ParamSlider(string labelKey, double min, double max, double defaultValue, double step,
                       Func<double, string> format, Brush? trackBrush = null)
    {
        Default = defaultValue;
        _format = format;

        var label = new TextBlock
        {
            Foreground = (Brush)FindResource("Text"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
        };
        label.SetResourceReference(TextBlock.TextProperty, labelKey);
        label.SetResourceReference(ToolTipProperty, "ResetParamTip");
        label.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { SetValueFromUser(Default); e.Handled = true; }
        };

        _reset = new Button
        {
            Style = (Style)FindResource("Ghost"),
            Content = "\uE7A7",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 10,
            MinWidth = 0,
            Padding = new Thickness(4, 2, 4, 2),
            Margin = new Thickness(4, 0, 0, 0),
            Foreground = (Brush)FindResource("Accent"),
            Visibility = Visibility.Hidden, // keeps the row height steady
        };
        _reset.SetResourceReference(ToolTipProperty, "Reset");
        _reset.Click += (_, _) => SetValueFromUser(Default);

        var labelStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        labelStack.Children.Add(label);
        labelStack.Children.Add(_reset);

        _valueBox = new TextBox
        {
            Style = (Style)FindResource("ValueBox"),
            Width = 66,
            HorizontalAlignment = HorizontalAlignment.Right,
            FontSize = 12,
        };
        _valueBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Keyboard.ClearFocus(); UpdateText(); e.Handled = true; }
        };
        _valueBox.LostKeyboardFocus += (_, _) => Commit();

        _track = new Border
        {
            Height = trackBrush != null ? 6 : 5,
            CornerRadius = new CornerRadius(3),
            Background = trackBrush ?? (Brush)FindResource("Line"),
            Margin = new Thickness(ThumbWidth / 2, 0, ThumbWidth / 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _fill = new Rectangle
        {
            Height = 5,
            RadiusX = 2.5,
            RadiusY = 2.5,
            Fill = (Brush)FindResource("Accent"),
            Visibility = trackBrush != null ? Visibility.Collapsed : Visibility.Visible,
        };
        _canvas = new Canvas { IsHitTestVisible = false };
        _notch = new Rectangle { Width = 1.5, Height = 11, Fill = (Brush)FindResource("Muted") };
        _canvas.Children.Add(_notch);
        _canvas.Children.Add(_fill);

        _slider = new Slider
        {
            Style = (Style)FindResource("ParamSliderStyle"),
            Minimum = min,
            Maximum = max,
            Value = defaultValue,
            SmallChange = step,
            LargeChange = step * 10,
            TickFrequency = step,
            IsSnapToTickEnabled = true,
        };
        _slider.ValueChanged += (_, e) =>
        {
            UpdateFill();
            UpdateText();
            if (!_silent) ValueChanged?.Invoke(e.NewValue);
        };
        _slider.MouseRightButtonUp += (_, e) =>
        {
            SetValueFromUser(Default);
            e.Handled = true;
        };

        var sliderGrid = new Grid { Height = 20 };
        sliderGrid.Children.Add(_track);
        sliderGrid.Children.Add(_canvas);
        sliderGrid.Children.Add(_slider);
        sliderGrid.SizeChanged += (_, _) => UpdateFill();

        _root = new Grid();
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        _root.ColumnDefinitions.Add(new ColumnDefinition());
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(_valueBox, 2);
        _sliderGrid = sliderGrid;
        _labels = labelStack;
        _root.Children.Add(labelStack);
        _root.Children.Add(_valueBox);
        _root.Children.Add(sliderGrid);
        Content = _root;
        Arrange(compact: false);

        UpdateText();
    }

    /// <summary>One line (label, slider, value) instead of two, for when there is little height.</summary>
    public bool Compact
    {
        get => _compact;
        set { if (_compact != value) Arrange(value); }
    }

    private void Arrange(bool compact)
    {
        _compact = compact;
        Margin = compact ? new Thickness(0, 1, 0, 2) : new Thickness(0, 3, 0, 5);
        _root.ColumnDefinitions[0].Width = new GridLength(compact ? 128 : 0);
        Grid.SetColumnSpan(_labels, compact ? 1 : 2);
        Grid.SetRow(_sliderGrid, compact ? 0 : 1);
        Grid.SetColumn(_sliderGrid, compact ? 1 : 0);
        Grid.SetColumnSpan(_sliderGrid, compact ? 1 : 3);
    }

    public double Value
    {
        get => _slider.Value;
        set
        {
            _silent = true;
            _slider.Value = value;
            _silent = false;
            UpdateFill();
            UpdateText();
        }
    }

    private void SetValueFromUser(double v) => _slider.Value = Math.Clamp(v, _slider.Minimum, _slider.Maximum);

    private void Commit()
    {
        string s = _valueBox.Text.Trim().TrimEnd('%', 'K', 'k', '°').Trim().Replace(',', '.');
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            SetValueFromUser(v);
        UpdateText();
    }

    private void UpdateText()
    {
        bool modified = IsModified;
        if (!_valueBox.IsKeyboardFocused) _valueBox.Text = _format(_slider.Value);
        _valueBox.Foreground = (Brush)FindResource(modified ? "Accent" : "Dim");
        _reset.Visibility = modified ? Visibility.Visible : Visibility.Hidden;
    }

    private void UpdateFill()
    {
        double w = _canvas.ActualWidth;
        if (w <= 0) return;
        double X(double v) => ThumbWidth / 2 + (v - _slider.Minimum) / (_slider.Maximum - _slider.Minimum) * (w - ThumbWidth);
        double a = X(Default), b = X(_slider.Value);
        Canvas.SetLeft(_notch, a - _notch.Width / 2);
        Canvas.SetTop(_notch, (_canvas.ActualHeight - _notch.Height) / 2);
        Canvas.SetLeft(_fill, Math.Min(a, b));
        Canvas.SetTop(_fill, (_canvas.ActualHeight - _fill.Height) / 2);
        _fill.Width = Math.Abs(b - a);
    }

    // ---- Formatters ----
    public static string Fixed2(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
    public static string Signed(double v) => v.ToString("+0;-0;0", CultureInfo.InvariantCulture);
    public static string Percent(double v) => v.ToString("0", CultureInfo.InvariantCulture) + "%";
    public static string Kelvin(double v) => v.ToString("0", CultureInfo.InvariantCulture) + " K";
    public static string Degrees(double v) => v.ToString("0", CultureInfo.InvariantCulture) + "°";
}
