// RL Launcher - ColorPickerPopup.cs
// Copyright (C) 2026 distresss
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace RLLauncher
{
    // Color picker with a saturation/brightness square, hue bar and hex input.
    internal sealed class ColorPickerPopup
    {
        private const double AreaWidth = 208;
        private const double AreaHeight = 132;

        private readonly Popup _popup;
        private readonly Rectangle _hueFill;
        private readonly Ellipse _areaThumb;
        private readonly Border _hueThumb;
        private readonly Border _preview;
        private readonly TextBox _hexBox;

        private Action<Color>? _onChanged;
        private FrameworkElement? _lastAnchor;
        private DateTime _closedAt = DateTime.MinValue;
        private bool _updatingText;
        private double _hue;
        private double _saturation;
        private double _value = 1;

        public ColorPickerPopup(FrameworkElement owner)
        {
            Brush Res(string key) => (Brush)owner.FindResource(key);

            // Saturation / brightness square.
            var area = new Grid
            {
                Width = AreaWidth,
                Height = AreaHeight,
                Background = Brushes.Transparent,
                Clip = new RectangleGeometry(new Rect(0, 0, AreaWidth, AreaHeight), 6, 6)
            };
            _hueFill = new Rectangle();
            area.Children.Add(_hueFill);
            area.Children.Add(new Rectangle
            {
                Fill = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0)
            });
            area.Children.Add(new Rectangle
            {
                Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90)
            });

            _areaThumb = new Ellipse
            {
                Width = 12,
                Height = 12,
                Stroke = Brushes.White,
                StrokeThickness = 2,
                Fill = Brushes.Transparent,
                Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.8 }
            };
            var areaThumbLayer = new Canvas { IsHitTestVisible = false };
            areaThumbLayer.Children.Add(_areaThumb);

            var areaHost = new Grid
            {
                Width = AreaWidth,
                Height = AreaHeight,
                Background = Brushes.Transparent,
                Cursor = Cursors.Cross
            };
            areaHost.Children.Add(area);
            areaHost.Children.Add(areaThumbLayer);

            areaHost.MouseLeftButtonDown += (_, e) =>
            {
                areaHost.CaptureMouse();
                PickArea(e.GetPosition(areaHost));
                e.Handled = true;
            };
            areaHost.MouseMove += (_, e) =>
            {
                if (areaHost.IsMouseCaptured)
                    PickArea(e.GetPosition(areaHost));
            };
            areaHost.MouseLeftButtonUp += (_, _) => areaHost.ReleaseMouseCapture();

            // Hue bar.
            var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(255, 0, 0), 0));
            rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(255, 255, 0), 1.0 / 6));
            rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(0, 255, 0), 2.0 / 6));
            rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(0, 255, 255), 3.0 / 6));
            rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(0, 0, 255), 4.0 / 6));
            rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(255, 0, 255), 5.0 / 6));
            rainbow.GradientStops.Add(new GradientStop(Color.FromRgb(255, 0, 0), 1));

            _hueThumb = new Border
            {
                Width = 8,
                Height = 18,
                CornerRadius = new CornerRadius(4),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(2),
                Background = Brushes.Transparent,
                Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.8 }
            };
            var hueThumbLayer = new Canvas { IsHitTestVisible = false };
            hueThumbLayer.Children.Add(_hueThumb);

            var hueHost = new Grid
            {
                Width = AreaWidth,
                Height = 18,
                Margin = new Thickness(0, 10, 0, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            hueHost.Children.Add(new Rectangle
            {
                Height = 12,
                RadiusX = 6,
                RadiusY = 6,
                Fill = rainbow,
                VerticalAlignment = VerticalAlignment.Center
            });
            hueHost.Children.Add(hueThumbLayer);

            hueHost.MouseLeftButtonDown += (_, e) =>
            {
                hueHost.CaptureMouse();
                PickHue(e.GetPosition(hueHost));
                e.Handled = true;
            };
            hueHost.MouseMove += (_, e) =>
            {
                if (hueHost.IsMouseCaptured)
                    PickHue(e.GetPosition(hueHost));
            };
            hueHost.MouseLeftButtonUp += (_, _) => hueHost.ReleaseMouseCapture();

            // Hex box with a preview of the colour.
            _preview = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(6),
                BorderBrush = Res("BorderHoverBrush"),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 8, 0)
            };
            _hexBox = new TextBox
            {
                MaxLength = 7,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = Res("TextBrush"),
                CaretBrush = Res("PurpleSoftBrush"),
                FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 0, 8, 0)
            };
            _hexBox.TextChanged += (_, _) =>
            {
                if (_updatingText || !TryParseHex(_hexBox.Text, out var typed))
                    return;

                SetFromColor(typed);
                Refresh(updateText: false);
                _onChanged?.Invoke(typed);
            };

            var hexRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(_preview, Dock.Left);
            hexRow.Children.Add(_preview);
            hexRow.Children.Add(new Border
            {
                Height = 28,
                Background = Res("WindowBrush"),
                BorderBrush = Res("BorderHoverBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Child = _hexBox
            });

            var stack = new StackPanel();
            stack.Children.Add(areaHost);
            stack.Children.Add(hueHost);
            stack.Children.Add(hexRow);

            var card = new Border
            {
                Margin = new Thickness(10),
                Padding = new Thickness(10),
                Background = Res("SurfaceBrush"),
                BorderBrush = Res("BorderHoverBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 0, Opacity = 0.45, Color = Colors.Black },
                Child = stack
            };

            _popup = new Popup
            {
                AllowsTransparency = true,
                StaysOpen = false,
                Placement = PlacementMode.Bottom,
                PopupAnimation = PopupAnimation.Fade,
                Child = card
            };
            _popup.Closed += (_, _) =>
            {
                _closedAt = DateTime.UtcNow;
                _lastAnchor = _popup.PlacementTarget as FrameworkElement;
                _onChanged = null;
            };
        }

        // Opens the picker under <anchor> showing <initial>; <onChanged> hears every change.
        public void Show(FrameworkElement anchor, Color initial, Action<Color> onChanged)
        {
            // Clicking the thing that owns the open picker closes it on mouse-down; the Click that
            // follows must not open it straight back up.
            if (ReferenceEquals(_lastAnchor, anchor) &&
                (DateTime.UtcNow - _closedAt).TotalMilliseconds < 250)
                return;

            _onChanged = null;
            SetFromColor(initial);
            Refresh(updateText: true);
            _onChanged = onChanged;

            _popup.PlacementTarget = anchor;
            _popup.IsOpen = true;
        }

        public void Close() => _popup.IsOpen = false;

        // ---- Picking ------------------------------------------------------------------------------

        private void PickArea(Point position)
        {
            _saturation = Math.Clamp(position.X / AreaWidth, 0, 1);
            _value = 1 - Math.Clamp(position.Y / AreaHeight, 0, 1);
            Refresh(updateText: true);
            _onChanged?.Invoke(FromHsv(_hue, _saturation, _value));
        }

        private void PickHue(Point position)
        {
            _hue = Math.Clamp(position.X / AreaWidth, 0, 1) * 359.9;
            Refresh(updateText: true);
            _onChanged?.Invoke(FromHsv(_hue, _saturation, _value));
        }

        private void Refresh(bool updateText)
        {
            var color = FromHsv(_hue, _saturation, _value);

            _hueFill.Fill = new SolidColorBrush(FromHsv(_hue, 1, 1));
            Canvas.SetLeft(_areaThumb, _saturation * AreaWidth - 6);
            Canvas.SetTop(_areaThumb, (1 - _value) * AreaHeight - 6);
            Canvas.SetLeft(_hueThumb, _hue / 359.9 * AreaWidth - 4);
            _preview.Background = new SolidColorBrush(color);

            if (updateText)
            {
                _updatingText = true;
                _hexBox.Text = "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");
                _updatingText = false;
            }
        }

        // ---- Colour maths -------------------------------------------------------------------------

        private void SetFromColor(Color color)
        {
            double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
            var max = Math.Max(r, Math.Max(g, b));
            var min = Math.Min(r, Math.Min(g, b));
            var delta = max - min;

            _value = max;
            _saturation = max <= 0 ? 0 : delta / max;

            // Greys have no hue of their own; keep the one the bar already shows.
            if (delta > 0.0001)
            {
                double hue;
                if (max == r)
                    hue = ((g - b) / delta) % 6;
                else if (max == g)
                    hue = (b - r) / delta + 2;
                else
                    hue = (r - g) / delta + 4;

                hue *= 60;
                if (hue < 0)
                    hue += 360;
                _hue = Math.Min(hue, 359.9);
            }
        }

        private static Color FromHsv(double hue, double saturation, double value)
        {
            hue = (hue % 360 + 360) % 360;
            var chroma = value * saturation;
            var x = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
            var m = value - chroma;

            double r, g, b;
            if (hue < 60) { r = chroma; g = x; b = 0; }
            else if (hue < 120) { r = x; g = chroma; b = 0; }
            else if (hue < 180) { r = 0; g = chroma; b = x; }
            else if (hue < 240) { r = 0; g = x; b = chroma; }
            else if (hue < 300) { r = x; g = 0; b = chroma; }
            else { r = chroma; g = 0; b = x; }

            return Color.FromRgb(ToByte(r + m), ToByte(g + m), ToByte(b + m));
        }

        private static byte ToByte(double channel) =>
            (byte)Math.Clamp((int)Math.Round(channel * 255), 0, 255);

        private static bool TryParseHex(string text, out Color color)
        {
            color = default;
            var hex = text.Trim().TrimStart('#');
            if (hex.Length != 6 ||
                !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number))
                return false;

            color = Color.FromRgb((byte)(number >> 16), (byte)(number >> 8), (byte)number);
            return true;
        }
    }
}
