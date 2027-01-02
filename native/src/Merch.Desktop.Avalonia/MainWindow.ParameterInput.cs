using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private sealed record NumberField(TextBlock Label, TextBox Box, Slider? Slider, double Factor, double Unit, bool Whole)
    {
        public Control Target => (Control?)Slider ?? Box;
    }
    private readonly Dictionary<TextBox, NumberField> _numbers = [];
    private readonly Dictionary<TextBox, string> _offsets = [];
    private IPointer? _parameterPointer;
    private NumberField? _scrubbing;
    private readonly Dictionary<TextBox, string?> _numberFocusText = [];
    private double _scrubX, _scrubValue;
    private string? _scrubOriginal;
    private object? _stepGroup;
    private TextBox? _stepBox;
    private long _lastStep;

    private string? ParameterText(TextBox box) => _offsets.TryGetValue(box, out var text) ? text : box.Text;
    private bool UpdateOffset(TextBox box)
    {
        if (!_offsets.ContainsKey(box)) return true;
        var text = box.Text ?? "";
        if (!_suppressSchedule && box.IsFocused &&
            (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) &&
             !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out n) || !double.IsFinite(n) || Math.Abs(n) > 1e7))
            return false;
        _offsets[box] = text;
        return true;
    }

    private void WireNumber(TextBlock label, TextBox box, Slider? slider = null, double factor = 1)
    {
        if (slider == null)
        {
            _offsets[box] = box.Text ?? "0";
            box.MaxLength = 96;
            string initial = _offsets[box];
            box.GotFocus += (_, _) => initial = _offsets[box];
            void Commit(bool cancel)
            {
                if (cancel) box.Text = initial;
                else if (_offsets[box] != box.Text)
                {
                    if (ParameterInput.TryEvaluate(box.Text, out var n) && Math.Abs(n) <= 1e7)
                        box.Text = StageNumber(n);
                    else
                    {
                        box.Text = initial;
                        SetStatus(en => I18n.T(en, "数值无效，已恢复原值。", "Invalid number. Original value restored."));
                    }
                }
            }
            box.LostFocus += (_, _) => Commit(false);
            box.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                Commit(e.Key == Key.Escape);
                FocusManager?.Focus(null);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }
        else
        {
            box.GotFocus += (_, _) => { _stepBox = null; _numberFocusText[box] = box.Text; };
            box.LostFocus += (_, _) => _numberFocusText.Remove(box);
        }
        bool whole = slider == _alphaBlack || slider == _alphaWhite;
        double unit = slider == _barcodeRatio ? .1 : slider == _alphaGamma ? .01 : 1;
        var n = new NumberField(label, box, slider, factor, unit, whole);
        _numbers.Add(box, n);
        label.Cursor = new Cursor(StandardCursorType.SizeWestEast);
        label.Background = Brushes.Transparent;
        label.PointerEntered += (_, _) => label.Foreground = _theme.Accent;
        label.PointerExited += (_, _) => label.Foreground = _theme.Muted;
        label.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(label).Properties.IsLeftButtonPressed || LayoutBusy) return;
            FocusManager?.Focus(null);
            e.Handled = true;
            if (e.ClickCount == 2) { ResetField(n.Target); return; }
            RecordComposition();
            _scrubbing = n;
            _scrubOriginal = box.Text;
            _scrubX = e.GetPosition(this).X;
            _scrubValue = Number(n);
            _parameterPointer = e.Pointer;
            e.Pointer.Capture(label);
        };
        label.PointerMoved += (_, e) =>
        {
            if (_parameterPointer != e.Pointer || _scrubbing != n) return;
            var distance = Math.Truncate((e.GetPosition(this).X - _scrubX) / 2);
            WriteNumber(n, _scrubValue + distance * Increment(n, e.KeyModifiers));
            e.Handled = true;
        };
        label.PointerReleased += (_, e) =>
        {
            if (_parameterPointer != e.Pointer) return;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        label.PointerCaptureLost += (_, _) =>
        {
            if (_scrubbing != n) return;
            _parameterPointer = null;
            _scrubbing = null;
            RecordComposition();
        };
        box.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!box.IsFocused || e.Delta.Y == 0 || LayoutBusy || e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            StepNumber(n, Math.Sign(e.Delta.Y), e.KeyModifiers);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private double Number(NumberField field) => field.Slider is { } slider ? slider.Value * field.Factor : StageOffset(field.Box);
    private static double Increment(NumberField field, KeyModifiers modifiers) => ParameterInput.Step(field.Unit,
        modifiers.HasFlag(KeyModifiers.Shift), modifiers.HasFlag(KeyModifiers.Alt), field.Whole);

    private void WriteNumber(NumberField field, double value)
    {
        if (field.Slider is { } slider)
        {
            double next = Math.Clamp(value / field.Factor, slider.Minimum, slider.Maximum);
            slider.Value = field.Whole ? Math.Round(next) : next;
            if (field.Box.IsFocused) field.Box.Text = StageNumber(slider.Value * field.Factor);
        }
        else field.Box.Text = StageNumber(Math.Clamp(value, -1e7, 1e7));
    }

    private void StepNumber(NumberField field, int direction, KeyModifiers modifiers)
    {
        long now = Environment.TickCount64;
        if (_stepBox != field.Box || now - _lastStep > 500) _stepGroup = new();
        _stepBox = field.Box;
        _lastStep = now;
        var previous = _textEdit;
        _textEdit = _stepGroup;
        try
        {
            double value = Number(field);
            // An untouched rounded percentage must not replace the slider's more precise value.
            if (_numberFocusText.GetValueOrDefault(field.Box) != field.Box.Text &&
                ParameterInput.TryEvaluate(field.Box.Text, out var entered)) value = entered;
            WriteNumber(field, value + direction * Increment(field, modifiers));
            if (field.Slider != null) _numberFocusText[field.Box] = field.Box.Text;
            field.Box.SelectAll();
        }
        finally { _textEdit = previous; }
    }

    private bool ParameterKey(KeyEventArgs e, IInputElement? focused)
    {
        if (_scrubbing is { } field)
        {
            if (e.Key == Key.Escape)
            {
                if (field.Slider == null) field.Box.Text = _scrubOriginal;
                else WriteNumber(field, _scrubValue);
                _parameterPointer?.Capture(null);
            }
            return true;
        }
        if (_sampleTarget != null)
        {
            if (e.Key == Key.Escape) StopSampling();
            return e.KeyModifiers != KeyModifiers.Alt;
        }
        if (_proof.IsVisible) return false;
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control && _sidebarPanel.IsVisible)
        {
            ShowPropertySearch();
            return true;
        }
        if (focused is not TextBox box || !_numbers.TryGetValue(box, out var n)) return false;
        if (e.Key is Key.Up or Key.Down && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            StepNumber(n, e.Key == Key.Up ? 1 : -1, e.KeyModifiers);
            return true;
        }
        if (e.Key == Key.Escape) return false;
        if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Key == Key.F11)
            FocusManager?.Focus(null);
        return false;
    }
}
