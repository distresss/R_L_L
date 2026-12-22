// RL Launcher - ColorRow.cs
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

namespace RLLauncher.GameMods
{
    // One color in a palette row (the values a user types, in normal 0-255 sRGB).
    internal readonly record struct RgbColor(byte R, byte G, byte B);

    // Handles the custom car color rows.
    internal static class ColorRow
    {
        public const int MinimumColors = 2;
        public const int MaximumColors = 24;

        public static bool TryParse(string? text, out List<RgbColor> colors, out string error)
        {
            colors = new List<RgbColor>();
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(text))
            {
                error = "Enter at least two colors, like 000000 FFFFFF.";
                return false;
            }

            var parts = text.Split(
                new[] { ' ', '\t', '\r', '\n', ',', ';', '|' },
                StringSplitOptions.RemoveEmptyEntries);

            foreach (var part in parts)
            {
                var value = part.Trim().TrimStart('#');
                if (value.Length != 6 ||
                    !int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number))
                {
                    error = $"\"{part}\" isn't a color. Use six hex digits, like B8B6E3.";
                    return false;
                }

                colors.Add(new RgbColor((byte)(number >> 16), (byte)(number >> 8), (byte)number));
            }

            if (colors.Count < MinimumColors)
            {
                error = "Enter at least two colors so the row has a gradient.";
                return false;
            }

            if (colors.Count > MaximumColors)
            {
                error = $"Use at most {MaximumColors} colors in one row.";
                return false;
            }

            return true;
        }

        public static bool TryParse(string? text, out List<RgbColor> colors) =>
            TryParse(text, out colors, out _);

        // The same row in a form that is easy to save and compare: upper-case, no "#", single spaces.
        public static string Normalize(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var parts = text.Split(
                new[] { ' ', '\t', '\r', '\n', ',', ';', '|' },
                StringSplitOptions.RemoveEmptyEntries);

            var normalized = parts
                .Select(part => part.Trim().TrimStart('#').ToUpperInvariant())
                .Where(part => part.Length > 0);

            return string.Join(" ", normalized);
        }

        // Spreads the user's colors evenly over the width the game's palette uses.
        public static List<RgbColor> Resample(IReadOnlyList<RgbColor> stops, int width)
        {
            var result = new List<RgbColor>(width);
            if (width <= 0 || stops.Count == 0)
                return result;

            if (stops.Count == 1 || width == 1)
            {
                for (var i = 0; i < width; i++)
                    result.Add(stops[Math.Min(i, stops.Count - 1)]);
                return result;
            }

            for (var i = 0; i < width; i++)
            {
                var position = (double)i / (width - 1) * (stops.Count - 1);
                var left = (int)Math.Floor(position);
                var right = Math.Min(left + 1, stops.Count - 1);
                var mix = position - left;

                result.Add(new RgbColor(
                    Mix(stops[left].R, stops[right].R, mix),
                    Mix(stops[left].G, stops[right].G, mix),
                    Mix(stops[left].B, stops[right].B, mix)));
            }

            return result;
        }

        private static byte Mix(byte from, byte to, double amount) =>
            (byte)Math.Clamp((int)Math.Round(from + (to - from) * amount), 0, 255);
    }
}
