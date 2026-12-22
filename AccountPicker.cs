// RL Launcher - AccountPicker.cs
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

using System.Collections;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace RLLauncher
{
    // What the account list needs to know to sort, group and filter itself. There is only one
    // window, so a static holder is the simplest way to share it with the converters below.
    internal static class AccountPickerState
    {
        // Sections and the search box only appear above this many accounts.
        public const int GroupingThreshold = 6;
        public const int RecentShown = 3;

        public static HashSet<string> Pinned { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        // Position of each pinned account (the order the user dragged them into).
        public static Dictionary<string, int> PinnedIndex { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public static Dictionary<string, int> RecentIndex { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public static string Search { get; set; } = string.Empty;
        public static int TotalCount { get; set; }
        public static int MatchCount { get; set; }
        public static bool Grouped { get; set; }
        public static Func<string, string?> StatusProvider { get; set; } = _ => null;

        public static bool IsSearching => Search.Length > 0;

        public static bool Matches(string name) =>
            !IsSearching || name.Contains(Search, StringComparison.OrdinalIgnoreCase);

        // 0 = pinned, 1 = recent, 2 = everything else (search results are one plain list).
        public static int RankOf(string name)
        {
            if (IsSearching)
                return 2;
            if (Pinned.Contains(name))
                return 0;
            if (Grouped && RecentIndex.ContainsKey(name))
                return 1;
            return 2;
        }

        // Section heading; empty means "no heading" (a short list is shown plain, as before).
        public static string GroupFor(string name)
        {
            if (IsSearching)
                return MatchCount == 1 ? "1 MATCH" : $"{MatchCount} MATCHES";
            if (!Grouped)
                return string.Empty;

            return RankOf(name) switch
            {
                0 => "PINNED",
                1 => "RECENT",
                _ => $"ALL ACCOUNTS · {TotalCount}"
            };
        }
    }

    internal sealed class AccountComparer : IComparer
    {
        public int Compare(object? x, object? y)
        {
            var a = x as string ?? string.Empty;
            var b = y as string ?? string.Empty;

            var rankA = AccountPickerState.RankOf(a);
            var rankB = AccountPickerState.RankOf(b);
            if (rankA != rankB)
                return rankA.CompareTo(rankB);

            if (rankA == 0)
            {
                var pinA = AccountPickerState.PinnedIndex.GetValueOrDefault(a, int.MaxValue);
                var pinB = AccountPickerState.PinnedIndex.GetValueOrDefault(b, int.MaxValue);
                if (pinA != pinB)
                    return pinA.CompareTo(pinB);
            }

            if (rankA == 1)
            {
                var indexA = AccountPickerState.RecentIndex.GetValueOrDefault(a, int.MaxValue);
                var indexB = AccountPickerState.RecentIndex.GetValueOrDefault(b, int.MaxValue);
                if (indexA != indexB)
                    return indexA.CompareTo(indexB);
            }

            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal abstract class AccountValueConverter : IValueConverter
    {
        public abstract object? Convert(string account);

        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is string account ? Convert(account) : null;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    internal sealed class AccountGroupConverter : AccountValueConverter
    {
        public override object? Convert(string account) => AccountPickerState.GroupFor(account);
    }

    internal sealed class AccountStatusConverter : AccountValueConverter
    {
        public override object? Convert(string account) => AccountPickerState.StatusProvider(account) ?? string.Empty;
    }

    // The pin star is filled and light purple when pinned, an outline in the muted colour otherwise.
    internal sealed class PinnedFillConverter : AccountValueConverter
    {
        public override object? Convert(string account) =>
            AccountPickerState.Pinned.Contains(account) ? PickerBrushes.Pinned : Brushes.Transparent;
    }

    internal sealed class PinnedStrokeConverter : AccountValueConverter
    {
        public override object? Convert(string account) =>
            AccountPickerState.Pinned.Contains(account) ? PickerBrushes.Pinned : PickerBrushes.Muted;
    }

    internal sealed class PinnedTipConverter : AccountValueConverter
    {
        public override object? Convert(string account) =>
            AccountPickerState.Pinned.Contains(account)
                ? "Pinned to the top (click to unpin)"
                : "Pin to the top";
    }

    internal static class PickerBrushes
    {
        public static readonly Brush Pinned = Make(0xC7, 0xB0, 0xFF);
        public static readonly Brush Muted = Make(0x93, 0x8A, 0x9F);

        private static Brush Make(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
