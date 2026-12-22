// RL Launcher - MatchMaps.cs
// Copyright (C) 2026 distresss
// Portions derived from RocketSwap (https://github.com/RocketSwapDev/RocketSwap),
// Copyright (C) RocketSwap contributors. Licensed under GPL-3.0.
// Changes: ported/adapted to C#/.NET and integrated into RL Launcher.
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

using System.IO;

namespace RLLauncher.GameMods
{
    // A stock arena the game already ships with. Id is the package file name the game asks for;
    // Label is the name players see.
    internal sealed record MatchMapChoice(string Id, string Label);

    // Known arenas, plus the stock hashes of the packages this launcher is
    // willing to replace. A map that isn't in this table is never touched, so a custom or damaged
    // map can't be turned into a broken alias.
    internal static class MatchMaps
    {
        public const string Default = "Park_Rainy_P.upk";

        private static readonly char[] Separators = { '/', '\\' };

        private static readonly string[] ExcludedPrefixes =
        {
            "labs_", "menu_", "bg_", "ko_", "hoops", "shattershot", "throwback",
            "haunted", "basketball", "hockey", "dropshot", "godball", "rs_lobby_"
        };

        private static readonly string[] ExcludedParts =
        {
            "_art_", "_fx_", "_signs", "_oob", "_vfx", "mapimage"
        };

        // Standardized arena names and labels so tools agree on what a
        // package means.
        public static IReadOnlyList<MatchMapChoice> Known { get; } = new[]
        {
            new MatchMapChoice("Underwater_P.upk", "AquaDome"),
            new MatchMapChoice("Underwater_GRS_P.upk", "AquaDome (Salty Shallows)"),
            new MatchMapChoice("Park_P.upk", "Beckwith Park"),
            new MatchMapChoice("Park_Bman_P.upk", "Beckwith Park (Gotham Night)"),
            new MatchMapChoice("Park_Night_P.upk", "Beckwith Park (Midnight)"),
            new MatchMapChoice("Park_Snowy_P.upk", "Beckwith Park (Snowy)"),
            new MatchMapChoice("Park_Rainy_P.upk", "Beckwith Park (Stormy)"),
            new MatchMapChoice("CS_P.upk", "Champions Field"),
            new MatchMapChoice("CS_Day_P.upk", "Champions Field (Day)"),
            new MatchMapChoice("CS_HW_P.upk", "Champions Field (Nike FC)"),
            new MatchMapChoice("Outlaw_P.upk", "Deadeye Canyon"),
            new MatchMapChoice("Outlaw_Oasis_P.upk", "Deadeye Canyon (Oasis)"),
            new MatchMapChoice("Stadium_P.upk", "DFH Stadium"),
            new MatchMapChoice("Stadium_10A_P.upk", "DFH Stadium (10th Anniversary)"),
            new MatchMapChoice("Stadium_Race_Day_P.upk", "DFH Stadium (Circuit)"),
            new MatchMapChoice("Stadium_Day_P.upk", "DFH Stadium (Day)"),
            new MatchMapChoice("Stadium_Winter_P.upk", "DFH Stadium (Snowy)"),
            new MatchMapChoice("Stadium_Foggy_P.upk", "DFH Stadium (Stormy)"),
            new MatchMapChoice("Woods_P.upk", "Drift Woods"),
            new MatchMapChoice("Woods_Night_P.upk", "Drift Woods (Night)"),
            new MatchMapChoice("Paname_Dusk_P.upk", "Estadio Vida"),
            new MatchMapChoice("Farm_P.upk", "Farmstead"),
            new MatchMapChoice("Farm_Night_P.upk", "Farmstead (Night)"),
            new MatchMapChoice("Farm_GRS_P.upk", "Farmstead (Pitched)"),
            new MatchMapChoice("Farm_HW_P.upk", "Farmstead (Spooky)"),
            new MatchMapChoice("CHN_Stadium_P.upk", "Forbidden Temple"),
            new MatchMapChoice("CHN_Stadium_Day_P.upk", "Forbidden Temple (Day)"),
            new MatchMapChoice("FNI_Stadium_P.upk", "Forbidden Temple (Fire & Ice)"),
            new MatchMapChoice("FF_Dusk_P.upk", "Futura Garden"),
            new MatchMapChoice("EuroStadium_P.upk", "Mannfield"),
            new MatchMapChoice("EuroStadium_Dusk_P.upk", "Mannfield (Dusk)"),
            new MatchMapChoice("EuroStadium_Night_P.upk", "Mannfield (Night)"),
            new MatchMapChoice("EuroStadium_SnowNight_P.upk", "Mannfield (Snowy)"),
            new MatchMapChoice("EuroStadium_Rainy_P.upk", "Mannfield (Stormy)"),
            new MatchMapChoice("NeoTokyo_Standard_P.upk", "Neo Tokyo"),
            new MatchMapChoice("NeoTokyo_Arcade_P.upk", "Neo Tokyo (Arcade)"),
            new MatchMapChoice("NeoTokyo_Toon_P.upk", "Neo Tokyo (Comic)"),
            new MatchMapChoice("NeoTokyo_Hax_P.upk", "Neo Tokyo (Hacked)"),
            new MatchMapChoice("Music_P.upk", "Neon Fields"),
            new MatchMapChoice("BB_P.upk", "Rivals Arena"),
            new MatchMapChoice("Beach_P.upk", "Salty Shores"),
            new MatchMapChoice("Beach_Night_P.upk", "Salty Shores (Night)"),
            new MatchMapChoice("Beach_Night_GRS_P.upk", "Salty Shores (Salty Fest)"),
            new MatchMapChoice("Street_P.upk", "Sovereign Heights"),
            new MatchMapChoice("ARC_Standard_P.upk", "Starbase ARC"),
            new MatchMapChoice("ARC_Darc_P.upk", "Starbase ARC (Aftermath)"),
            new MatchMapChoice("Mall_Day_P.upk", "The Block"),
            new MatchMapChoice("TrainStation_P.upk", "Urban Central"),
            new MatchMapChoice("TrainStation_Dawn_P.upk", "Urban Central (Dawn)"),
            new MatchMapChoice("TrainStation_Night_P.upk", "Urban Central (Night)"),
            new MatchMapChoice("UtopiaStadium_P.upk", "Utopia Coliseum"),
            new MatchMapChoice("UtopiaStadium_Dusk_P.upk", "Utopia Coliseum (Dusk)"),
            new MatchMapChoice("UtopiaStadium_Lux_P.upk", "Utopia Coliseum (Gilded)"),
            new MatchMapChoice("UtopiaStadium_Snow_P.upk", "Utopia Coliseum (Snowy)"),
            new MatchMapChoice("UF_Day_P.upk", "Utopia Field (Day)"),
            new MatchMapChoice("UF_Night_P.upk", "Utopia Field (Night)"),
            new MatchMapChoice("Wasteland_S_P.upk", "Wasteland"),
            new MatchMapChoice("Wasteland_Night_S_P.upk", "Wasteland (Night)"),
            new MatchMapChoice("Wasteland_GRS_P.upk", "Wasteland (Pitched)")
        };

        private static readonly Dictionary<string, string> Hashes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["ARC_Darc_P.upk"] = "d07004a7e076e19ed80ab8239c22691ffc2cce372e871b1a35bc110785e0846e",
            ["ARC_P.upk"] = "1247a135c4d36b06c5b42385a6a39a5460413b73eeed7639946cdfc73e04dd7a",
            ["ARC_Standard_P.upk"] = "738ac090e2e6e0cb336bc52b3f611ac691922787cb996a9de753e49b7543ae8c",
            ["BB_P.upk"] = "80b5fd183ec8112f6a3f32e1de6c3eb493d805d71d67aeddcaa33d24dfaa9f55",
            ["Beach_Night_GRS_P.upk"] = "cffa997d47deff09b0e98d2d9abaac3d95f3f95c83898f05be7756a562c1a50e",
            ["Beach_Night_P.upk"] = "7d91a373857e14ab47153a25efddbd00b16d0ff8ac49b2fdd32131d46b4f9c51",
            ["Beach_P.upk"] = "52322d9591862e575a731ff7b4af954833091afb46af5ebc8858eac963e2e081",
            ["CHN_Stadium_Day_P.upk"] = "7b39b14997172949e8eef957d5f5929cdae69cab03dc7c84fb01f24ce479587e",
            ["CHN_Stadium_P.upk"] = "b68bcd1aed844bafd135ec9e35396b092e18d3f51ee42ca26576365855f4a3a2",
            ["CS_Day_P.upk"] = "b821050d04401036e44baf30ffc546e647b592d7d99581536cfc0be44f93f403",
            ["CS_HW_P.upk"] = "38b36c8a25de1779c4ad719b2da73c9333a88930f2a9dc8c8527c05b524c0baf",
            ["CS_P.upk"] = "2ae43c80de556cf6d9ea25b1daf670b2faec230dd2a9c23ee3d84864cc3a745f",
            ["EuroStadium_Dusk_P.upk"] = "9818bea593329a8fd960d8d4cd7970161abbf5680e091b1e2d2664bc1c668a76",
            ["EuroStadium_Night_P.upk"] = "8a2ecf67393011ff313e67dda3c3fd27f081271f42d70a12122a6e98f3ed2395",
            ["EuroStadium_P.upk"] = "57bcea99e44b9fcba414c8c33aca30c9b6aba740e46c62f98550694fda723f91",
            ["EuroStadium_Rainy_P.upk"] = "e95fd322e12fadc71e2cb3f11c72a9e95789e9025c780658bbba6e9cd7bb6f69",
            ["EuroStadium_SnowNight_P.upk"] = "bb9ca9ce133a2410f81bdfee9ca194203a4b13188ad81c2db2480b3ead25b541",
            ["Farm_GRS_P.upk"] = "79eb8d83decad123e5d6c975622a35442cb27142b116b1f870124098768c51ad",
            ["Farm_HW_P.upk"] = "546e1b7aaf9b950f70d11beca80a692d6f7f3f90abee5f53eec778f95fc6f1d0",
            ["Farm_Night_P.upk"] = "efbabcac12bfce5d8f84d8bffbd4d1f4562931f862473dee54a9e4fc523540fe",
            ["Farm_P.upk"] = "4a6aa6cee4df9912e2c1b2dbc279357a0c96853213af8397c701add95ed9bfac",
            ["FF_Dusk_P.upk"] = "f49c31acb92b41ca7e5875f7774a0eeba5cef4d20d2ff87a67820c973afbb9a7",
            ["FNI_Stadium_P.upk"] = "78409d04bf88b1f622cedba370af4391e90d1c4fb1ec74d260bc569d585ccf8f",
            ["Mall_Day_P.upk"] = "1c0cb46074c348f5f7447a5116c5f5a285485651acccb2caed95fed56584b8eb",
            ["Music_P.upk"] = "ff88c1cfad8b5b1df6e19ac9a2ec5384b329b71db658865dd9be9649efdecdad",
            ["NeoTokyo_Arcade_P.upk"] = "0738dc404165038fb6e94cbe0b687958abf8e3fc27848be3525d51c7afced014",
            ["NeoTokyo_Hax_P.upk"] = "847c24e531d7ef90f866029182235ccedda5e189c03f8876d6e15c74a3b51458",
            ["NeoTokyo_P.upk"] = "6f564874625b7cc449309ec77e3095fd7fac618b1ce6de8772756645e2e87c57",
            ["NeoTokyo_Standard_P.upk"] = "3671fc115c4f87514228af7710e11d8fa43662d5a94e7021e141f7a650ad172c",
            ["NeoTokyo_Toon_P.upk"] = "9caf356830cfc5dd72611f553a6c9c3e347345e2f9765e74c8a559105bcb0642",
            ["Outlaw_Oasis_P.upk"] = "5d395ec320d5ad3514163bd84b6cb12d3784bb70dd1f9a7e4cf591df8a9d0638",
            ["Outlaw_P.upk"] = "85b00f7507a8640721d5d7d565de533c3f4c76bab76660dc99ac09add65dfb43",
            ["Paname_Dusk_P.upk"] = "1cc759181cf3c6d3bf6b2d05e569ba3267f9272b825e940ccb49ff4b1b59eed8",
            ["Park_Bman_P.upk"] = "76a75735ea45b726d435058ca06bb08dacfaa7e43acc8e897696e8f6238fe046",
            ["Park_Night_P.upk"] = "ee1632bc955a97deaeb4a7d6d56c85cf5b34c40c54337d4b09a043f2ac4ed0cd",
            ["Park_P.upk"] = "d9966b70d649da60307dc18fcacb476d5ae63365dbe8cee21359264d56c5ad80",
            ["Park_Rainy_P.upk"] = "2098e863fec5ccdde1c013c128e2b562084da75d5fb2558b6b9a6e8975eabf15",
            ["Park_Snowy_P.upk"] = "836f65c7fe956f63e6ad54cbb83aa9fb1586eb35470b710e1bd362f2318248c3",
            ["Stadium_10A_P.upk"] = "e6e36db0490a2a2e154854a5e61778f734fbba9d744ab05552cf9b40005ebe5a",
            ["Stadium_Day_P.upk"] = "7ee8ac284653f6e28444e371b6fa59d6b1b653e82d4f995ff4b7e5c995b57f26",
            ["Stadium_Foggy_P.upk"] = "c923b5fa84bafa8201281eadbc93e6d79129919bd43b7cdf62c10e0bf1963521",
            ["Stadium_P.upk"] = "7d496c9238f50a266cafa8b6c00615fecabb76b68e7f9531f73e820f0edfef32",
            ["Stadium_Race_Day_P.upk"] = "99e56069ff34541cafc34083664c009caeb544c9a78871ebc808320661c4e6f7",
            ["Stadium_Winter_P.upk"] = "5648cb7063f8002d84775648d7133dd76ad6484114796148eb7c4919a720ed33",
            ["Street_P.upk"] = "581b0be1cd7d9f771741127e56fb731eeb294b023f34bbb49ecd52216b0c518e",
            ["Swoosh_P.upk"] = "2db490572453d01eae58aace506c039f2f4869d87534ccbfc8fd80a531ed775f",
            ["TrainStation_Dawn_P.upk"] = "41a2ed430ae956789110382ee56bf0beec0a591b80687055e14452878e00b5e4",
            ["TrainStation_Night_P.upk"] = "146bcf46c7a109a9c1a739511a0850a02f9613f05fe384daa3505987f68b6674",
            ["TrainStation_P.upk"] = "b72c5a16d349147d144fadd974d3d15745b9e43191705775343ac95928be19fe",
            ["UF_Day_P.upk"] = "9727add0e5bfe62bddb53d87fbc6e477a9bbb124984f40fe26ed24a02365226b",
            ["UF_Night_P.upk"] = "42183be346cf3730313a8cf4fab6f4206fc4f7560ca1f4090e9baec5086395f9",
            ["Underwater_GRS_P.upk"] = "5e049b09a6d8bb6316cf835a8fef2e674c18a5ccf58c85173107ff4b84d075b4",
            ["Underwater_P.upk"] = "ec16e8723d2f185fe7cb7e8df4bf6f05ee38c2fb2d1009b689df7cf0ae6d35ab",
            ["UtopiaStadium_Dusk_P.upk"] = "48432e5fe4b605596b6d3cb226c8daa0acc70e7b308f2a2ab62d2942419483ca",
            ["UtopiaStadium_Lux_P.upk"] = "51c27ea89dc213999c0b21f08e403600ee3605e6cbc5bde0a35aacf9775e8082",
            ["UtopiaStadium_P.upk"] = "5d674b7fe6ee57b698bca80b425ccf9ff1449a953a60fa1c8dfe84660fbeed25",
            ["UtopiaStadium_Snow_P.upk"] = "707a4e499aee804d797e260c10918a62d3c801ea3b411e0e293448ae6183102f",
            ["Wasteland_GRS_P.upk"] = "7bd8ce0f4b6ab5539d4c8fa4adaba70b4a3d9289fa574f5e3b572c50304e9ff8",
            ["Wasteland_Night_P.upk"] = "d0a3b777f3895e3ea8b530778743078533639440f13bcc2ed416f248187c856e",
            ["Wasteland_Night_S_P.upk"] = "ab1435ebc3e376d1a9bdba6621ebabf7cb051a027adb43a8b41d6abb9252afce",
            ["Wasteland_P.upk"] = "6835b6940a6236c3976836bdc352a02e758a363febd1ce12baca526fd0e79ea4",
            ["Wasteland_S_P.upk"] = "7245cdc2df5ccc2784fd047ff79b2fd03684f9010afd81ae7cee095e01e9eeb5",
            ["Woods_Forest_P.upk"] = "0a018753a76f22902fceeaf7a8ca972c35f1868dfb71dc42e69c317b2b116c38",
            ["Woods_Night_P.upk"] = "d8ee53106691b919010653ebbf7a678aa4f3f72e61154941ddadfb01fc0b6573",
            ["Woods_P.upk"] = "0837b39d86946e2a8784184ca700b0d2df211180e18151bd7b1383560239938b"
        };

        public static bool IsCandidate(string fileName)
        {
            var low = fileName.ToLowerInvariant();
            if (!low.EndsWith("_p.upk", StringComparison.Ordinal))
                return false;
            if (ExcludedPrefixes.Any(low.StartsWith))
                return false;
            if (ExcludedParts.Any(low.Contains))
                return false;
            return true;
        }

        // Only stock packages are ever replaced. The hashes were taken from a stock 2026 install;
        // a game update changes them, and then the safe answer is to leave those files alone.
        public static bool IsKnownStock(string fileName) => Hashes.ContainsKey(fileName);

        public static string? StockHash(string fileName) =>
            Hashes.TryGetValue(fileName, out var hash) ? hash : null;

        public static MatchMapChoice? Find(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return null;
            foreach (var choice in Known)
            {
                if (string.Equals(choice.Id, fileName, StringComparison.OrdinalIgnoreCase))
                    return choice;
            }

            return null;
        }

        public static string Label(string? fileName) =>
            fileName == null
                ? "Game default"
                : Find(fileName)?.Label ?? Path.GetFileNameWithoutExtension(fileName);

        public static string? PlainFileName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;
            var name = value.Trim();
            if (name.IndexOfAny(Separators) >= 0 || name.Contains("..", StringComparison.Ordinal))
                return null;
            if (!name.EndsWith(".upk", StringComparison.OrdinalIgnoreCase) || name.Length > 80)
                return null;
            return name;
        }

        // The maps that are both known and actually present, sorted the way a player expects.
        public static IReadOnlyList<MatchMapChoice> Available(string? cookedFolder)
        {
            if (string.IsNullOrEmpty(cookedFolder))
                return Known;

            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var file in Directory.EnumerateFiles(cookedFolder, "*_P.upk"))
                    present.Add(Path.GetFileName(file));
            }
            catch
            {
                return Known;
            }

            return Known.Where(c => present.Contains(c.Id))
                .OrderBy(c => c.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
