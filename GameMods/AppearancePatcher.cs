// RL Launcher - AppearancePatcher.cs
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

using System.Buffers.Binary;
using System.IO;
using System.Text.RegularExpressions;

namespace RLLauncher.GameMods
{
    // What the appearance part of the game mods should do. The launcher fills this from GameModSettings;
    // the patcher only sees plain choices, so it can be tested without the window.
    internal sealed class AppearanceOptions
    {
        public bool HideDemoEffects { get; init; }
        public bool FlipResetEnabled { get; init; }
        public string FlipResetColor { get; init; } = GameModSettings.DefaultFlipResetColor;

        // An extra row at the end of the car palettes. Primary is the blue/orange team palette; secondary
        // is the accent palette. Either one can be used on its own.
        public bool PrimaryColorRowEnabled { get; init; }
        public string PrimaryColorRow { get; init; } = GameModSettings.DefaultColorRow;
        public bool SecondaryColorRowEnabled { get; init; }
        public string SecondaryColorRow { get; init; } = GameModSettings.DefaultColorRow;

        public bool Any => HideDemoEffects || FlipResetEnabled || PrimaryColorRowEnabled || SecondaryColorRowEnabled;

        public IReadOnlyList<string> Features
        {
            get
            {
                var features = new List<string>();
                if (HideDemoEffects)
                    features.Add(AppearancePatcher.HideDemoFeature);
                if (FlipResetEnabled)
                    features.Add(AppearancePatcher.FlipResetFeature);
                if (PrimaryColorRowEnabled)
                    features.Add(AppearancePatcher.PrimaryColorRowFeature);
                if (SecondaryColorRowEnabled)
                    features.Add(AppearancePatcher.SecondaryColorRowFeature);
                return features;
            }
        }
    }

    // Applies the appearance edits that live in TAGame.upk. It always rebuilds the whole file from the
    // verified stock bytes with every selected choice, so turning one thing off really restores that part
    // and never stacks patches. The stock bytes come from the backup layer's saved original, exactly like
    // Auto GG. Edits that only change values keep the package's layout; emptying the demolition emitter list
    // and adding car color rows grow an export and use the general repack, which the container supports.
    internal sealed class AppearancePatcher
    {
        public const string PackagePath = "TAGame/CookedPCConsole/TAGame.upk";
        public const string HideDemoFeature = "hide-demo-effects";
        public const string FlipResetFeature = "flip-reset";
        public const string PrimaryColorRowFeature = "car-primary-row";
        public const string SecondaryColorRowFeature = "car-secondary-row";
        public const string PatcherVersion = "appearance-4";

        // SHA-256 of stock TAGame.upk builds verified-stock list names.
        public static readonly IReadOnlySet<string> KnownStockSha256 = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ceda0affb4986cfa6600d35276f6663cbedfc4d18212474b45e3a335d0e44972",
            "6294bbe9ed83f7590e68dfde6a2b4ce7a3dd4268966ef89a0c4f69ac639bccb9",
            "599bbd96ae751d7700484c287a94906b090ecd4c1e4c77493e5c9628cce34215",
            "b233261704826de92b5b58332152e3ec986da1febbac712629681a9a7adea0a1",
            "a2ddd009f8d6266ae39199375f8646466714d8bb9127187d90e306b52ec04eea"
        };

        private static readonly Regex ColorPattern = new("^[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant);

        private const string DemoParticleSystem = "Vehicle_Shared.FX.Demolished_New_PS";
        private const string FlipResetParticleSystem = "FX_FlipReset.FlipReset_P";

        // Car palette exports and their stock sizes. Primary rows are 10 swatches wide (70 stock
        // colors, 7 rows); the accent row is 15 wide (105 stock colors, 7 rows).
        private const string PrimaryBluePalette = "CarColors.BlueTeamV3";
        private const string PrimaryOrangePalette = "CarColors.OrangeTeamV3";
        private const string SecondaryPalette = "CarColors.Accent";
        private const int PrimaryPaletteWidth = 10;
        private const int PrimaryStockColors = 70;
        private const int SecondaryPaletteWidth = 15;
        private const int SecondaryStockColors = 105;
        private const int StockPaletteRows = 7;

        private readonly GameModBackup _backup;
        private readonly string _installRoot;
        private readonly string _dataDirectory;
        private readonly UpkKeyring _keys;
        private readonly IReadOnlySet<string> _knownStock;
        private readonly Action<string>? _log;

        public AppearancePatcher(string installRoot, string dataDirectory, UpkKeyring keys,
            IReadOnlySet<string>? knownStock = null, Action<string>? log = null)
        {
            _installRoot = installRoot;
            _dataDirectory = dataDirectory;
            _keys = keys;
            _knownStock = knownStock ?? KnownStockSha256;
            _log = log;
            _backup = new GameModBackup(installRoot, dataDirectory, log);
        }

        public bool IsKnownStock(string sha256) => IsStock(sha256);

        public GameModInspection Inspect() => _backup.Inspect(PackagePath);

        // The built-in list is the first choice. The official Epic/Legendary manifest is the second, so
        // a game update that changes the stock file still works without a launcher update.
        private bool IsStock(string? sha256) =>
            sha256 != null &&
            (_knownStock.Contains(sha256) || OfficialStock.Matches(_installRoot, PackagePath, sha256));

        public GameModResult Restore()
        {
            var inspection = _backup.Inspect(PackagePath);
            if (inspection.Error == null &&
                inspection.Entry != null &&
                inspection.Status == GameModFileStatus.Modified &&
                inspection.CurrentSha256 != null &&
                IsStock(inspection.CurrentSha256))
                return _backup.Rebaseline(PackagePath, inspection.CurrentSha256);

            return _backup.Restore(PackagePath);
        }

        public GameModResult Apply(AppearanceOptions options)
        {
            if (!options.Any)
                return new GameModResult(GameModOutcome.Refused, PackagePath,
                    "No appearance changes are selected. Use Restore to put the original back.");

            try
            {
                if (!GameModFileOps.TryResolveTarget(_installRoot, PackagePath, out var rel, out var full, out var pathError))
                    return new GameModResult(GameModOutcome.Refused, PackagePath, pathError);

                var inspection = _backup.Inspect(PackagePath);
                if (inspection.Error != null)
                    return new GameModResult(GameModOutcome.Failed, rel, inspection.Error);

                // If a game update replaced a file R_L_L had already managed, adopt the new stock file as
                // the saved original, but only when its hash is a recognised stock build. Anything else
                // is refused and left untouched.
                if (inspection.Entry != null && inspection.Status == GameModFileStatus.Modified)
                {
                    var currentHash = inspection.CurrentSha256;
                    if (currentHash == null || !IsStock(currentHash))
                        return new GameModResult(GameModOutcome.Refused, rel,
                            "This game version isn't recognised (the file's SHA-256 is " + (currentHash ?? "unknown") +
                            "). Appearance changes only touch game builds R_L_L knows, so nothing was changed.");

                    var rebased = _backup.Rebaseline(PackagePath, currentHash);
                    if (!rebased.Succeeded)
                        return rebased;

                    inspection = _backup.Inspect(PackagePath);
                    if (inspection.Error != null)
                        return new GameModResult(GameModOutcome.Failed, rel, inspection.Error);
                }

                // 1. The stock bytes the patch is built from.
                byte[] baseline;
                if (inspection.Entry == null)
                {
                    if (!File.Exists(full))
                        return new GameModResult(GameModOutcome.Refused, rel, "TAGame.upk was not found in the game folder.");

                    baseline = File.ReadAllBytes(full);
                    var hash = Sha256(baseline);
                    if (!IsStock(hash))
                        return new GameModResult(GameModOutcome.Refused, rel,
                            "This game version isn't recognised (the file's SHA-256 is " + hash + "). Appearance " +
                            "changes only touch game builds R_L_L knows, so nothing was changed.");
                }
                else
                {
                    if (!IsStock(inspection.Entry.OriginalSha256))
                        return new GameModResult(GameModOutcome.Refused, rel,
                            "The saved original isn't a recognised game build, so nothing was changed.");

                    if (inspection.BackupPath == null || !File.Exists(inspection.BackupPath))
                        return new GameModResult(GameModOutcome.Failed, rel, "The saved original is missing. Nothing was changed.");

                    baseline = File.ReadAllBytes(inspection.BackupPath);
                    if (!string.Equals(Sha256(baseline), inspection.Entry.OriginalSha256, StringComparison.OrdinalIgnoreCase))
                        return new GameModResult(GameModOutcome.Failed, rel,
                            "The saved original doesn't match its recorded hash. Nothing was changed.");
                }

                // 2. Build and check the patched package without touching the game folder.
                var patched = BuildPatched(baseline, options);

                // 3. Let the backup layer back up, swap in and verify.
                var workFolder = Path.Combine(_dataDirectory, "work");
                Directory.CreateDirectory(workFolder);
                var workFile = Path.Combine(workFolder, "TAGame.upk.patched");
                File.WriteAllBytes(workFile, patched);
                try
                {
                    var result = _backup.Apply(PackagePath, workFile, options.Features, null, PatcherVersion);
                    if (!result.Succeeded)
                        return result;

                    // 4. Open what is in the game folder now; roll back if it doesn't hold up.
                    var problem = VerifyInstalled(full, options);
                    if (problem != null)
                    {
                        var rollback = _backup.Restore(PackagePath);
                        return new GameModResult(GameModOutcome.Failed, rel,
                            "The installed file failed its final check (" + problem + "). " +
                            (rollback.Succeeded ? "The original was restored." : "Restoring the original also failed: " + rollback.Message));
                    }

                    return result;
                }
                finally
                {
                    GameModFileOps.TryDelete(workFile);
                }
            }
            catch (UpkFormatException ex)
            {
                _log?.Invoke("Appearance: " + ex);
                return new GameModResult(GameModOutcome.Failed, PackagePath, ex.Message + " Nothing was changed.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException)
            {
                _log?.Invoke("Appearance: " + ex);
                return new GameModResult(GameModOutcome.Failed, PackagePath, "Couldn't complete: " + ex.Message);
            }
        }

        // The stock package with the selected appearance edits. Throws UpkFormatException when anything
        // about the package or the targets is off.
        internal byte[] BuildPatched(byte[] baseline, AppearanceOptions options)
        {
            var opened = UpkContainer.Open(baseline, _keys);
            var plain = UpkContainer.Unpack(baseline, opened);
            var package = UpkPackage.Parse(plain);
            var edited = (byte[])plain.Clone();

            if (options.HideDemoEffects)
                edited = ApplyHideDemoEffects(package, edited);

            if (options.FlipResetEnabled)
                ApplyFlipResetColor(package, edited, options.FlipResetColor);

            if (options.PrimaryColorRowEnabled)
            {
                edited = ApplyColorRow(package, edited, options.PrimaryColorRow,
                    PrimaryPaletteWidth, PrimaryStockColors,
                    PrimaryBluePalette, PrimaryOrangePalette);
            }

            if (options.SecondaryColorRowEnabled)
            {
                edited = ApplyColorRow(package, edited, options.SecondaryColorRow,
                    SecondaryPaletteWidth, SecondaryStockColors, SecondaryPalette);
            }

            byte[] repacked;
            string? problem;
            if (edited.Length == plain.Length)
            {
                // Same-size edits keep the original loader layout exactly.
                repacked = UpkContainer.RepackSameLayout(baseline, edited, _keys);
                problem = UpkContainer.VerifyLayoutPreserved(baseline, repacked, _keys)
                    ?? UpkContainer.VerifyRepack(repacked, edited, _keys, exact: true);
            }
            else
            {
                // Grown exports are appended at the end of the plain package. This repack keeps the
                // file prefix, the header size and the chunk layout exactly as the game shipped them and
                // only grows the last chunk (the game rejects packages whose header fields were
                // recalculated).
                repacked = UpkContainer.RepackGrowLast(baseline, edited, _keys);
                problem = UpkContainer.VerifyGrowLayout(baseline, repacked, _keys)
                    ?? UpkContainer.VerifyRepack(repacked, edited, _keys);
            }

            if (problem != null)
                throw new UpkFormatException("The patched package failed its check: " + problem);

            var verify = VerifyBytes(repacked, options);
            if (verify != null)
                throw new UpkFormatException("The patched package doesn't contain the expected changes: " + verify);

            return repacked;
        }

        // Empties the particle system's emitter list (smoke, sparks, debris, flash and the BOOM! text all
        // live there). Nothing else is touched: the demolition banner and every other effect stay as they are.
        private static byte[] ApplyHideDemoEffects(UpkPackage package, byte[] edited)
        {
            var particleSystem = package.FindExport(DemoParticleSystem, "ParticleSystem")
                ?? throw new UpkFormatException("The demolition particle system wasn't found in TAGame.upk.");

            var emitters = package.FindProperty(particleSystem, "Emitters")
                ?? throw new UpkFormatException("The demolition particle system has no emitter list.");

            var data = package.ObjectData(particleSystem);
            var count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(emitters.ValueOffset, 4));
            if (count > 0)
            {
                // The array's tag size has to shrink together with its count. Writing only a zero count
                // leaves the old element bytes inside the tag, so the game's loader reads the next tag
                // from the middle of them and the game crashes at startup. The shortened object is
                // copied to the end of the package like every other grown export.
                edited = UpkExportGrow.ReplaceExportData(package, edited, particleSystem,
                    RewriteArrayAsEmpty(data, emitters));
            }

            return edited;
        }

        // Returns a copy of the object's data in which the array property is empty: count 0, tag size 4
        // (just the count) and the old element bytes removed, so the tag stays consistent with its data.
        private static byte[] RewriteArrayAsEmpty(ReadOnlySpan<byte> data, UpkProperty array)
        {
            var sizeAt = array.TagOffset + 16;               // name(8) + type(8), then the size field
            var valueAt = array.ValueOffset;
            var valueEnd = valueAt + array.Size;
            if (array.Type != "ArrayProperty" || array.Size < 4 || valueAt != array.TagOffset + 24 ||
                valueEnd > data.Length)
                throw new UpkFormatException($"The {array.Name} array has an unexpected layout, so it can't be emptied.");

            var result = new byte[data.Length - (array.Size - 4)];
            data.Slice(0, valueAt).CopyTo(result);
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(sizeAt, 4), 4);
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(valueAt, 4), 0);
            data.Slice(valueEnd).CopyTo(result.AsSpan(valueAt + 4));
            return result;
        }

        // Writes the eight-entry lookup table of FX_FlipReset.FlipReset_P.ParticleModuleColor.StartColor.
        private static void ApplyFlipResetColor(UpkPackage package, byte[] edited, string color)
        {
            if (!TryFindFlipResetTable(package, out _, out var lookup, out var error) || lookup == null)
                throw new UpkFormatException(error);

            var values = FlipResetLookup(color);
            var module = lookup.Module;
            var at = checked((int)module.SerialOffset + lookup.ValueOffset + 4);
            if (at < 0 || at + values.Length * 4 > edited.Length)
                throw new UpkFormatException("The flip reset lookup table is outside the package.");

            for (var i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteSingleLittleEndian(edited.AsSpan(at + i * 4, 4), values[i]);
        }

        // Adds one palette row to each target export. The stock entries stay byte-for-byte as they were;
        // the new row is appended at the end. Debug entries are one per swatch, exactly like the stock
        // layout, so the color picker shows the new row too.
        private static byte[] ApplyColorRow(UpkPackage package, byte[] edited, string rowText, int width,
            int stockColors, params string[] paths)
        {
            if (!ColorRow.TryParse(rowText, out var stops, out var rowError))
                throw new UpkFormatException("The car color row isn't valid: " + rowError);

            var row = ColorRow.Resample(stops, width);
            foreach (var path in paths)
            {
                var export = package.FindExport(path, "CarColorSet_TA")
                    ?? throw new UpkFormatException($"The {path} palette wasn't found in TAGame.upk.");

                var replacement = BuildColorRowExport(package, export, row, stockColors);
                edited = UpkExportGrow.ReplaceExportData(package, edited, export, replacement);
            }

            return edited;
        }

        private static byte[] BuildColorRowExport(UpkPackage package, UpkExport export,
            IReadOnlyList<RgbColor> row, int stockColors)
        {
            var path = package.ExportPath(export);
            var raw = package.ObjectData(export).ToArray();
            var props = package.ReadProperties(export);

            var colors = FindPaletteProperty(props, "Colors");
            var debug = FindPaletteProperty(props, "DebugColors");
            var valueCount = FindPaletteProperty(props, "ValueCount");
            if (colors == null || debug == null || valueCount == null)
                throw new UpkFormatException($"The {path} palette doesn't have the expected format.");

            var colorCount = ReadPaletteInt32(raw, colors.ValueOffset, path);
            var debugCount = ReadPaletteInt32(raw, debug.ValueOffset, path);
            if (colorCount != stockColors || debugCount != stockColors)
                throw new UpkFormatException(
                    $"The {path} palette has an unexpected size ({colorCount} colors, {debugCount} debug entries; " +
                    $"expected {stockColors} of each). Nothing was changed.");
            if (colors.Size != 4 + colorCount * 16)
                throw new UpkFormatException($"The {path} palette color list is damaged.");

            var entries = ReadPaletteDebugEntries(package, export, debug, debugCount, path);
            var stockRows = stockColors / row.Count;
            var newCount = colorCount + row.Count;

            var colorsPayload = new byte[4 + newCount * 16];
            BinaryPrimitives.WriteInt32LittleEndian(colorsPayload, newCount);
            raw.AsSpan(colors.ValueOffset + 4, colorCount * 16).CopyTo(colorsPayload.AsSpan(4));
            for (var i = 0; i < row.Count; i++)
                WriteColor(colorsPayload.AsSpan(4 + (colorCount + i) * 16, 16), row[i]);

            var last = entries[^1];
            var entryBytes = debug.Size - 4;
            var template = raw.AsSpan(last.Start, last.End - last.Start).ToArray();
            var colorOffset = last.Color!.ValueOffset - last.Start;

            var debugPayload = new byte[4 + entryBytes + row.Count * template.Length];
            BinaryPrimitives.WriteInt32LittleEndian(debugPayload, newCount);
            raw.AsSpan(debug.ValueOffset + 4, entryBytes).CopyTo(debugPayload.AsSpan(4));
            var writeAt = 4 + entryBytes;
            foreach (var color in row)
            {
                var copy = (byte[])template.Clone();
                WriteColor(copy.AsSpan(colorOffset, 16), color);
                copy.CopyTo(debugPayload, writeAt);
                writeAt += copy.Length;
            }

            var mutable = raw;
            BinaryPrimitives.WriteInt32LittleEndian(mutable.AsSpan(valueCount.ValueOffset, 4), stockRows + 1);

            // Replace the arrays from the end of the object towards the start. Any property bytes
            // between them (ValueCount, for example) then keep their edited values while they move.
            var arrays = new[]
            {
                (Property: colors, Payload: colorsPayload),
                (Property: debug, Payload: debugPayload)
            };
            foreach (var array in arrays.OrderByDescending(a => a.Property.ValueOffset))
            {
                BinaryPrimitives.WriteInt32LittleEndian(
                    mutable.AsSpan(array.Property.TagOffset + 16, 4), array.Payload.Length);
                mutable = ReplacePaletteRange(mutable, array.Property.ValueOffset, array.Property.Size, array.Payload);
            }

            return mutable;
        }

        private static UpkProperty? FindPaletteProperty(IReadOnlyList<UpkProperty> props, string name) =>
            props.FirstOrDefault(p => p.ArrayIndex == 0 && p.Name == name);

        private static int ReadPaletteInt32(byte[] data, int offset, string path)
        {
            if (offset < 0 || offset + 4 > data.Length)
                throw new UpkFormatException($"The {path} palette is damaged.");

            return BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
        }

        private static List<PaletteDebugEntry> ReadPaletteDebugEntries(UpkPackage package, UpkExport export,
            UpkProperty debug, int count, string path)
        {
            var entries = new List<PaletteDebugEntry>(count);
            var at = debug.ValueOffset + 4;
            for (var i = 0; i < count; i++)
            {
                var props = package.ReadNestedProperties(export, at, out var end);
                if (props.Count == 0 || end <= at)
                    throw new UpkFormatException($"The {path} palette debug list is damaged.");

                var color = props.FirstOrDefault(p =>
                    p.ArrayIndex == 0 && p.Name == "Color" && p.Type == "StructProperty" && p.Size == 16)
                    ?? throw new UpkFormatException($"The {path} palette debug entry has no color.");

                entries.Add(new PaletteDebugEntry(at, end, color));
                at = end;
            }

            if (at != debug.ValueOffset + debug.Size)
                throw new UpkFormatException($"The {path} palette debug list has an unexpected size.");

            return entries;
        }

        private static byte[] ReplacePaletteRange(byte[] data, int offset, int size, byte[] payload)
        {
            if (offset < 0 || size < 0 || (long)offset + size > data.Length)
                throw new UpkFormatException("A palette array is outside the object's data.");

            var result = new byte[data.Length - size + payload.Length];
            data.AsSpan(0, offset).CopyTo(result);
            payload.CopyTo(result, offset);
            data.AsSpan(offset + size).CopyTo(result.AsSpan(offset + payload.Length));
            return result;
        }

        private static void WriteColor(Span<byte> destination, RgbColor color)
        {
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(0, 4), color.R / 255f);
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(4, 4), color.G / 255f);
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(8, 4), color.B / 255f);
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(12, 4), 1f);
        }

        private sealed record PaletteDebugEntry(int Start, int End, UpkProperty Color);

        // The eight floats used: [minimum, maximum, r, g, b, r, g, b] in linear color.
        internal static float[] FlipResetLookup(string color)
        {
            if (color == null || !ColorPattern.IsMatch(color))
                throw new UpkFormatException("The flip reset color must be six hex digits, like B8B6E3.");

            var red = Linear(color, 0);
            var green = Linear(color, 2);
            var blue = Linear(color, 4);
            var minimum = Math.Min(red, Math.Min(green, blue));
            var maximum = Math.Max(red, Math.Max(green, blue));
            return new[]
            {
                (float)minimum, (float)maximum,
                (float)red, (float)green, (float)blue,
                (float)red, (float)green, (float)blue
            };
        }

        private static double Linear(string hex, int start)
        {
            var value = Convert.ToInt32(hex.Substring(start, 2), 16) / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        private sealed record FlipResetTable(UpkExport Module, int ValueOffset);

        private static bool TryFindFlipResetTable(UpkPackage package, out byte[]? values, out FlipResetTable? table, out string error)
        {
            values = null;
            table = null;
            error = string.Empty;

            var particleSystem = package.FindExport(FlipResetParticleSystem, "ParticleSystem");
            if (particleSystem == null)
            {
                error = "The flip reset particle system wasn't found in TAGame.upk.";
                return false;
            }

            var emitters = package.FindProperty(particleSystem, "Emitters");
            if (emitters == null || !TryReadReference(package, particleSystem, emitters.ValueOffset, 0, out var emitter))
            {
                error = "The flip reset particle system has no readable emitter.";
                return false;
            }

            var lods = package.FindProperty(emitter, "LODLevels");
            if (lods == null || !TryReadReference(package, emitter, lods.ValueOffset, 0, out var lod))
            {
                error = "The flip reset emitter has no readable level of detail.";
                return false;
            }

            var modules = package.FindProperty(lod, "Modules");
            if (modules == null)
            {
                error = "The flip reset level of detail has no modules.";
                return false;
            }

            var moduleData = package.ObjectData(lod);
            var moduleCount = BinaryPrimitives.ReadInt32LittleEndian(moduleData.Slice(modules.ValueOffset, 4));
            if (moduleCount < 0 || modules.ValueOffset + 4 + moduleCount * 4 > moduleData.Length)
            {
                error = "The flip reset module list is damaged.";
                return false;
            }

            UpkExport? colorModule = null;
            for (var i = 0; i < moduleCount; i++)
            {
                var index = BinaryPrimitives.ReadInt32LittleEndian(moduleData.Slice(modules.ValueOffset + 4 + i * 4, 4));
                if (index <= 0 || index > package.Exports.Count)
                    continue;

                var candidate = package.Exports[index - 1];
                if (package.ExportClassName(candidate) == "ParticleModuleColor")
                {
                    colorModule = candidate;
                    break;
                }
            }

            if (colorModule == null)
            {
                error = "The flip reset color module wasn't found.";
                return false;
            }

            var startColor = package.FindProperty(colorModule, "StartColor");
            if (startColor == null)
            {
                error = "The flip reset color module has no StartColor.";
                return false;
            }

            var inner = package.ReadNestedProperties(colorModule, startColor.ValueOffset);
            var lookup = inner.FirstOrDefault(p => p.ArrayIndex == 0 && p.Name == "LookupTable");
            if (lookup == null)
            {
                error = "The flip reset color table wasn't found.";
                return false;
            }

            var moduleRaw = package.ObjectData(colorModule);
            if (lookup.ValueOffset + 4 + 8 * 4 > moduleRaw.Length)
            {
                error = "The flip reset color table is too small.";
                return false;
            }

            var count = BinaryPrimitives.ReadInt32LittleEndian(moduleRaw.Slice(lookup.ValueOffset, 4));
            if (count < 8)
            {
                error = "The flip reset color table has fewer entries than expected.";
                return false;
            }

            var floats = new byte[8 * 4];
            moduleRaw.Slice(lookup.ValueOffset + 4, floats.Length).CopyTo(floats);
            values = floats;
            table = new FlipResetTable(colorModule, lookup.ValueOffset);
            return true;
        }

        private static bool TryReadReference(UpkPackage package, UpkExport owner, int listOffset, int index, out UpkExport export)
        {
            export = null!;
            var data = package.ObjectData(owner);
            if (listOffset < 0 || listOffset + 8 + index * 4 > data.Length)
                return false;

            var count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(listOffset, 4));
            if (count <= index)
                return false;

            var reference = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(listOffset + 4 + index * 4, 4));
            if (reference <= 0 || reference > package.Exports.Count)
                return false;

            export = package.Exports[reference - 1];
            return true;
        }

        private string? VerifyInstalled(string fullPath, AppearanceOptions options)
        {
            try
            {
                return VerifyBytes(File.ReadAllBytes(fullPath), options);
            }
            catch (IOException ex)
            {
                return ex.Message;
            }
        }

        private string? VerifyBytes(byte[] file, AppearanceOptions options)
        {
            try
            {
                var package = UpkPackage.Parse(UpkContainer.Unpack(file, _keys));

                if (options.HideDemoEffects)
                {
                    var particleSystem = package.FindExport(DemoParticleSystem, "ParticleSystem");
                    if (particleSystem == null)
                        return "the demolition particle system is missing";

                    var emitters = package.FindProperty(particleSystem, "Emitters");
                    if (emitters == null)
                        return "the demolition emitter list is missing";

                    var count = BinaryPrimitives.ReadInt32LittleEndian(
                        package.ObjectData(particleSystem).Slice(emitters.ValueOffset, 4));
                    if (count != 0)
                        return "the demolition emitters are still listed";
                }

                if (options.FlipResetEnabled)
                {
                    if (!TryFindFlipResetTable(package, out var actual, out _, out var error))
                        return error;

                    var expected = new byte[8 * 4];
                    var values = FlipResetLookup(options.FlipResetColor);
                    for (var i = 0; i < values.Length; i++)
                        BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(i * 4, 4), values[i]);

                    if (actual == null || !actual.AsSpan().SequenceEqual(expected))
                        return "the flip reset color didn't read back correctly";
                }

                if (options.PrimaryColorRowEnabled)
                {
                    var problem = VerifyColorRow(package, options.PrimaryColorRow,
                        PrimaryPaletteWidth, PrimaryStockColors, PrimaryBluePalette, PrimaryOrangePalette);
                    if (problem != null)
                        return problem;
                }

                if (options.SecondaryColorRowEnabled)
                {
                    var problem = VerifyColorRow(package, options.SecondaryColorRow,
                        SecondaryPaletteWidth, SecondaryStockColors, SecondaryPalette);
                    if (problem != null)
                        return problem;
                }

                return null;
            }
            catch (UpkFormatException ex)
            {
                return ex.Message;
            }
        }

        private string? VerifyColorRow(UpkPackage package, string rowText, int width, int stockColors,
            params string[] paths)
        {
            if (!ColorRow.TryParse(rowText, out var stops, out var rowError))
                return "a car color row is invalid: " + rowError;

            var row = ColorRow.Resample(stops, width);
            var stockRows = stockColors / width;

            foreach (var path in paths)
            {
                var export = package.FindExport(path, "CarColorSet_TA");
                if (export == null)
                    return $"the {path} palette is missing";

                var raw = package.ObjectData(export).ToArray();
                var props = package.ReadProperties(export);
                var colors = FindPaletteProperty(props, "Colors");
                var debug = FindPaletteProperty(props, "DebugColors");
                var valueCount = FindPaletteProperty(props, "ValueCount");
                if (colors == null || debug == null || valueCount == null)
                    return $"the {path} palette has the wrong format";

                var colorCount = ReadPaletteInt32(raw, colors.ValueOffset, path);
                var debugCount = ReadPaletteInt32(raw, debug.ValueOffset, path);
                if (colorCount != stockColors + width)
                    return $"the {path} palette has {colorCount} colors, expected {stockColors + width}";
                if (debugCount != colorCount)
                    return $"the {path} palette has {debugCount} debug entries, expected {colorCount}";
                if (ReadPaletteInt32(raw, valueCount.ValueOffset, path) != stockRows + 1)
                    return $"the {path} palette shows the wrong number of rows";

                for (var i = 0; i < width; i++)
                {
                    var at = colors.ValueOffset + 4 + (stockColors + i) * 16;
                    if (!ColorMatches(raw, at, row[i]))
                        return $"the {path} palette color row didn't read back correctly";
                }

                var entries = ReadPaletteDebugEntries(package, export, debug, colorCount, path);
                for (var i = 0; i < width; i++)
                {
                    var entry = entries[stockColors + i];
                    if (!ColorMatches(raw, entry.Color.ValueOffset, row[i]))
                        return $"the {path} palette debug colors didn't read back correctly";
                }
            }

            return null;
        }

        private static bool ColorMatches(byte[] data, int offset, RgbColor color)
        {
            if (offset < 0 || offset + 16 > data.Length)
                return false;

            return BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset, 4)) == color.R / 255f &&
                   BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset + 4, 4)) == color.G / 255f &&
                   BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset + 8, 4)) == color.B / 255f &&
                   BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset + 12, 4)) == 1f;
        }

        private static string Sha256(byte[] data) =>
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();
    }
}
