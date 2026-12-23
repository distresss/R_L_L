// RL Launcher - PerformanceModePatcher.cs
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

using System.IO;
using System.Text;
using System.Text.Json;

namespace RLLauncher.GameMods
{
    internal enum PerformanceModeStatus
    {
        NotManaged,  // performance mode is off (or was never used)
        Applied,     // the settings file matches what R_L_L last wrote
        Modified,    // the game or user changed the settings file since then
        Missing,     // the settings file isn't there (or can't be read)
        Error        // the performance-mode record or its backup can't be used
    }

    internal sealed class PerformanceModeInspection
    {
        public PerformanceModeStatus Status { get; init; }
        public string? CurrentSha256 { get; init; }
        public int ChangedOverrideCount { get; init; }
        public string? Error { get; init; }
    }

    internal sealed class PerformanceModeState
    {
        public const int CurrentVersion = 1;

        public int Version { get; set; } = CurrentVersion;
        public bool Enabled { get; set; }
        public string ConfigPath { get; set; } = string.Empty;
        public string BackupFileName { get; set; } = string.Empty;
        public string OriginalSha256 { get; set; } = string.Empty;
        public string? AppliedSha256 { get; set; }
        public DateTime FirstAppliedUtc { get; set; }
        public DateTime LastChangedUtc { get; set; }
    }

    // Applies a fixed set of graphics optimizations (lower textures, shadows, effects and so on) to
    // Rocket League's TASystemSettings.ini while leaving everything else - resolution, borderless
    // mode and any other personal choices - exactly as the player has it.
    //
    // The settings file lives in the player's Documents folder, outside the game install folder, so
    // it can't be handled by GameModBackup. This class follows the same rules: the original file is
    // backed up before the first change, writes are verified, and a small record remembers what was
    // done so turning the toggle off can put the original values back. If Rocket League rewrites the
    // file while performance mode is on, status is checked per optimization key, the optimization
    // values are reapplied without touching personal settings, and turning it off restores only
    // the optimization keys while keeping newer personal settings. A changed optimization value is
    // kept as the player's new normal value for when performance mode is turned off, while the
    // optimization value still wins while it stays on.
    internal sealed class PerformanceModePatcher
    {
        public const string RelativePath = "TASystemSettings.ini";
        public const string StateFileName = "performance-mode.json";

        private const string BackupFolderName = "config-backups";
        private const string LockFileName = "performance-mode.lock";

        private static readonly UTF8Encoding StrictUtf8 = new(false, true);
        private static readonly UTF8Encoding Utf8NoBom = new(false);

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        // Graphics/performance optimizations taken from the user's OPTI configuration, applied to the
        // player's own file so personal/system-dependent keys are left alone: resolution and display
        // mode (ResX, ResY, Borderless, Fullscreen, AutoDetectDesktopResolution), refresh/framerate
        // sync (UseVsync, CustomFPS, UncappedFramerate, WaitForGPU), dynamic resolution scaling,
        // multi-display/console/GPU-tiling settings, mobile-only settings, the audio backend, and
        // IniVersion timestamps. ScreenPercentage is part of the optimizations.
        private static readonly (string Section, string Key, string Value)[] Overrides =
        {
            ("SystemSettings", "StaticDecals", "False"),
            ("SystemSettings", "DynamicDecals", "True"),
            ("SystemSettings", "UnbatchedDecals", "False"),
            ("SystemSettings", "DecalCullDistanceScale", "0.500000"),
            ("SystemSettings", "DynamicLights", "False"),
            ("SystemSettings", "DynamicShadows", "False"),
            ("SystemSettings", "LightEnvironmentShadows", "False"),
            ("SystemSettings", "CompositeDynamicLights", "False"),
            ("SystemSettings", "SHSecondaryLighting", "False"),
            ("SystemSettings", "DirectionalLightmaps", "False"),
            ("SystemSettings", "MotionBlur", "False"),
            ("SystemSettings", "MotionBlurPause", "True"),
            ("SystemSettings", "MotionBlurSkinning", "1"),
            ("SystemSettings", "DepthOfField", "False"),
            ("SystemSettings", "AmbientOcclusion", "False"),
            ("SystemSettings", "Bloom", "False"),
            ("SystemSettings", "bAllowLightShafts", "False"),
            ("SystemSettings", "Distortion", "False"),
            ("SystemSettings", "FilteredDistortion", "False"),
            ("SystemSettings", "DropParticleDistortion", "False"),
            ("SystemSettings", "bAllowDownsampledTranslucency", "False"),
            ("SystemSettings", "SpeedTreeLeaves", "False"),
            ("SystemSettings", "SpeedTreeFronds", "False"),
            ("SystemSettings", "OnlyStreamInTextures", "False"),
            ("SystemSettings", "LensFlares", "False"),
            ("SystemSettings", "FogVolumes", "False"),
            ("SystemSettings", "FloatingPointRenderTargets", "False"),
            ("SystemSettings", "OneFrameThreadLag", "False"),
            ("SystemSettings", "AllowRadialBlur", "False"),
            ("SystemSettings", "AllowSubsurfaceScattering", "False"),
            ("SystemSettings", "AllowImageReflections", "False"),
            ("SystemSettings", "AllowImageReflectionShadowing", "False"),
            ("SystemSettings", "bAllowSeparateTranslucency", "False"),
            ("SystemSettings", "bAllowPostprocessMLAA", "False"),
            ("SystemSettings", "bAllowHighQualityMaterials", "False"),
            ("SystemSettings", "bUseTranslucentArenaShaders", "True"),
            ("SystemSettings", "MaxFilterBlurSampleCount", "1"),
            ("SystemSettings", "SkeletalMeshLODBias", "1"),
            ("SystemSettings", "ParticleLODBias", "1"),
            ("SystemSettings", "DetailMode", "0"),
            ("SystemSettings", "MaxDrawDistanceScale", "1"),
            ("SystemSettings", "ShadowFilterQualityBias", "0"),
            ("SystemSettings", "MaxAnisotropy", "8"),
            ("SystemSettings", "MaxMultiSamples", "1"),
            ("SystemSettings", "bAllowD3D9MSAA", "False"),
            ("SystemSettings", "bAllowTemporalAA", "False"),
            ("SystemSettings", "TemporalAA_MinDepth", "500.000000"),
            ("SystemSettings", "TemporalAA_StartDepthVelocityScale", "100.000000"),
            ("SystemSettings", "MinShadowResolution", "64"),
            ("SystemSettings", "MinPreShadowResolution", "8"),
            ("SystemSettings", "MaxShadowResolution", "1120"),
            ("SystemSettings", "MaxWholeSceneDominantShadowResolution", "1344"),
            ("SystemSettings", "ShadowFadeResolution", "32"),
            ("SystemSettings", "PreShadowFadeResolution", "16"),
            ("SystemSettings", "ShadowFadeExponent", "0.250000"),
            ("SystemSettings", "AllowApexCloth", "False"),
            ("SystemSettings", "ScreenPercentage", "100.000000"),
            ("SystemSettings", "SceneCaptureStreamingMultiplier", "1.000000"),
            ("SystemSettings", "ShadowTexelsPerPixel", "1.273240"),
            ("SystemSettings", "PreShadowResolutionFactor", "0.500000"),
            ("SystemSettings", "bEnableBranchingPCFShadows", "False"),
            ("SystemSettings", "bAllowHardwareShadowFiltering", "False"),
            ("SystemSettings", "TessellationAdaptivePixelsPerTriangle", "48.000000"),
            ("SystemSettings", "bEnableForegroundShadowsOnWorld", "False"),
            ("SystemSettings", "bEnableForegroundSelfShadowing", "False"),
            ("SystemSettings", "bAllowWholeSceneDominantShadows", "False"),
            ("SystemSettings", "bUseConservativeShadowBounds", "False"),
            ("SystemSettings", "ShadowFilterRadius", "2.000000"),
            ("SystemSettings", "ShadowDepthBias", "0.012000"),
            ("SystemSettings", "PerObjectShadowTransition", "60.000000"),
            ("SystemSettings", "PerSceneShadowTransition", "600.000000"),
            ("SystemSettings", "CSMSplitPenumbraScale", "0.500000"),
            ("SystemSettings", "CSMSplitSoftTransitionDistanceScale", "4.000000"),
            ("SystemSettings", "CSMSplitDepthBiasScale", "0.500000"),
            ("SystemSettings", "CSMMinimumFOV", "40.000000"),
            ("SystemSettings", "CSMFOVRoundFactor", "4.000000"),
            ("SystemSettings", "UnbuiltWholeSceneDynamicShadowRadius", "20000.000000"),
            ("SystemSettings", "UnbuiltNumWholeSceneDynamicShadowCascades", "3"),
            ("SystemSettings", "WholeSceneShadowUnbuiltInteractionThreshold", "50"),
            ("SystemSettings", "bAllowFracturedDamage", "False"),
            ("SystemSettings", "NumFracturedPartsScale", "1.000000"),
            ("SystemSettings", "FractureDirectSpawnChanceScale", "1.000000"),
            ("SystemSettings", "FractureRadialSpawnChanceScale", "1.000000"),
            ("SystemSettings", "FractureCullDistanceScale", "1.000000"),
            ("SystemSettings", "bForceCPUAccessToGPUSkinVerts", "false"),
            ("SystemSettings", "bDisableSkeletalInstanceWeights", "false"),
            ("SystemSettings", "HighPrecisionGBuffers", "False"),
            ("SystemSettings", "AllowPerFrameSleep", "True"),
            ("SystemSettings", "AllowPerFrameYield", "True"),
            ("SystemSettings", "ApexLODResourceBudget", "1000000000000000000000.0"),
            ("SystemSettings", "ApexDestructionMaxChunkIslandCount", "2500"),
            ("SystemSettings", "ApexDestructionMaxShapeCount", "0"),
            ("SystemSettings", "ApexDestructionMaxChunkSeparationLOD", "1.0"),
            ("SystemSettings", "ApexDestructionMaxActorCreatesPerFrame", "-1"),
            ("SystemSettings", "ApexDestructionMaxFracturesProcessedPerFrame", "-1"),
            ("SystemSettings", "ApexDestructionSortByBenefit", "True"),
            ("SystemSettings", "ApexGRBEnable", "false"),
            ("SystemSettings", "ApexGRBGPUMemSceneSize", "128"),
            ("SystemSettings", "ApexGRBGPUMemTempDataSize", "128"),
            ("SystemSettings", "ApexGRBMeshCellSize", "7.5"),
            ("SystemSettings", "ApexGRBNonPenSolverPosIterCount", "9;"),
            ("SystemSettings", "ApexGRBFrictionSolverPosIterCount", "3;"),
            ("SystemSettings", "ApexGRBFrictionSolverVelIterCount", "3;"),
            ("SystemSettings", "ApexGRBSkinWidth", "0.025"),
            ("SystemSettings", "ApexGRBMaxLinearAcceleration", "1000000.0"),
            ("SystemSettings", "bEnableParallelAPEXClothingFetch", "True"),
            ("SystemSettings", "bApexClothingAsyncFetchResults", "False"),
            ("SystemSettings", "ApexClothingAvgSimFrequencyWindow", "60"),
            ("SystemSettings", "ApexClothingAllowAsyncCooking", "True"),
            ("SystemSettings", "ApexClothingAllowApexWorkBetweenSubsteps", "FALSE"),
            ("SystemSettings", "TEXTUREGROUP_World", "(MinLODSize=1,MaxLODSize=392,LODBias=1,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_WorldNormalMap", "(MinLODSize=1,MaxLODSize=128,LODBias=1,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_WorldSpecular", "(MinLODSize=1,MaxLODSize=128,LODBias=1,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_Character", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_CharacterNormalMap", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_CharacterSpecular", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_Weapon", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_WeaponNormalMap", "(MinLODSize=1,MaxLODSize=128,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_WeaponSpecular", "(MinLODSize=1,MaxLODSize=128,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_Vehicle", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_VehicleNormalMap", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_VehicleSpecular", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_Cinematic", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_Effects", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_EffectsNotFiltered", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_Skybox", "(MinLODSize=1,MaxLODSize=128,LODBias=2,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_UI", "(MinLODSize=1,MaxLODSize=512,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_Lightmap", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_Shadowmap", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,NumStreamedMips=3,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_RenderTarget", "(MinLODSize=1,MaxLODSize=1024,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_MobileFlattened", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_ProcBuilding_Face", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_ProcBuilding_LightMap", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_Terrain_Heightmap", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_Terrain_Weightmap", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_ImageBasedReflection", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_Bokeh", "(MinLODSize=1,MaxLODSize=128,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "FullEffectIntensity", "False"),
            ("SystemSettings", "bAllowBetterModulatedShadows", "FALSE"),
            ("SystemSettings", "TEXTUREGROUP_ColorLookupTable", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettings", "TEXTUREGROUP_Pitch", "(MinLODSize=1,MaxLODSize=256,LODBias=0,MinMagFilter=Aniso,MipFilter=Point,MipGenSettings=TMGS_SimpleAverage)"),
            ("SystemSettingsScreenshot", "MaxAnisotropy", "8"),
        };

        private readonly string _dataDirectory;
        private readonly object _gate = new();

        public PerformanceModePatcher(string dataDirectory, string? configPath = null)
        {
            if (string.IsNullOrWhiteSpace(dataDirectory))
                throw new ArgumentException("The data folder is required.", nameof(dataDirectory));

            _dataDirectory = GameModFileOps.NormalizeDirectory(dataDirectory);
            ConfigPath = string.IsNullOrWhiteSpace(configPath)
                ? ResolveDefaultConfigPath()
                : Path.GetFullPath(configPath);
        }

        public string ConfigPath { get; }

        private string StatePath => Path.Combine(_dataDirectory, StateFileName);
        private string BackupFolder => Path.Combine(_dataDirectory, BackupFolderName);

        public static string ResolveDefaultConfigPath()
        {
            var relative = Path.Combine("My Games", "Rocket League", "TAGame", "Config", RelativePath);
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrWhiteSpace(documents) && !string.IsNullOrWhiteSpace(userProfile))
                documents = Path.Combine(userProfile, "Documents");

            var primary = string.IsNullOrWhiteSpace(documents) ? relative : Path.Combine(documents, relative);
            if (File.Exists(primary))
                return primary;

            // Some Windows setups redirect Documents but also keep a plain Documents folder.
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                var fallback = Path.Combine(userProfile, "Documents", relative);
                if (!string.Equals(fallback, primary, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(fallback))
                    return fallback;
            }

            return primary;
        }

        // ---- Inspection -----------------------------------------------------------------------------

        public PerformanceModeInspection Inspect()
        {
            try
            {
                if (!TryLoadState(out var state, out var stateError))
                    return new PerformanceModeInspection { Status = PerformanceModeStatus.Error, Error = stateError };

                if (!state.Enabled)
                    return new PerformanceModeInspection { Status = PerformanceModeStatus.NotManaged };

                if (!TryGetBackupPath(state, out _, out var backupError))
                    return new PerformanceModeInspection { Status = PerformanceModeStatus.Error, Error = backupError };

                if (!TryReadBytes(ConfigPath, out var currentBytes, out var readError))
                {
                    return File.Exists(ConfigPath)
                        ? new PerformanceModeInspection { Status = PerformanceModeStatus.Error, Error = readError }
                        : new PerformanceModeInspection { Status = PerformanceModeStatus.Missing };
                }

                if (!TryDecode(currentBytes, out var currentText, out _, out var decodeError))
                    return new PerformanceModeInspection { Status = PerformanceModeStatus.Error, Error = decodeError };

                // Check the optimization keys themselves rather than the whole file hash. Changing a
                // resolution or controls setting rewrites the file too, but leaves performance mode
                // fully in place.
                var changedOverrides = CountChangedOverrides(ReadValues(currentText));
                return new PerformanceModeInspection
                {
                    Status = changedOverrides == 0
                        ? PerformanceModeStatus.Applied
                        : PerformanceModeStatus.Modified,
                    CurrentSha256 = GameModFileOps.Sha256Hex(currentBytes),
                    ChangedOverrideCount = changedOverrides
                };
            }
            catch (Exception ex)
            {
                return new PerformanceModeInspection { Status = PerformanceModeStatus.Error, Error = ex.Message };
            }
        }

        // ---- Apply and restore ----------------------------------------------------------------------

        public GameModResult Apply()
        {
            lock (_gate)
            {
                try
                {
                    Directory.CreateDirectory(_dataDirectory);
                    using var processLock = TryAcquireLock(out var lockError);
                    if (processLock == null)
                        return Done(GameModOutcome.Failed, lockError);

                    if (!TryLoadState(out var state, out var stateError))
                        return Done(GameModOutcome.Failed, stateError);

                    return ApplyCore(state);
                }
                catch (Exception ex)
                {
                    return Done(GameModOutcome.Failed, "Unexpected error: " + ex.Message);
                }
            }
        }

        public GameModResult Restore()
        {
            lock (_gate)
            {
                try
                {
                    Directory.CreateDirectory(_dataDirectory);
                    using var processLock = TryAcquireLock(out var lockError);
                    if (processLock == null)
                        return Done(GameModOutcome.Failed, lockError);

                    if (!TryLoadState(out var state, out var stateError))
                        return Done(GameModOutcome.Failed, stateError);

                    return RestoreCore(state);
                }
                catch (Exception ex)
                {
                    return Done(GameModOutcome.Failed, "Unexpected error: " + ex.Message);
                }
            }
        }

        private GameModResult ApplyCore(PerformanceModeState state)
        {
            if (!File.Exists(ConfigPath))
                return Done(GameModOutcome.Failed,
                    "Rocket League's settings file wasn't found (looked in " + ConfigPath +
                    "). Launch the game once so it creates the file, then try again.");

            if (!TryReadBytes(ConfigPath, out var currentBytes, out var readError))
                return Done(GameModOutcome.Failed, "Couldn't read Rocket League's settings file: " + readError);

            if (state.Enabled && !TryGetBackupPath(state, out _, out var backupError))
                return Done(GameModOutcome.Failed, backupError);

            if (!TryDecode(currentBytes, out var text, out var hasBom, out var decodeError))
                return Done(GameModOutcome.Failed, decodeError);

            var currentHash = GameModFileOps.Sha256Hex(currentBytes);
            var newline = DetectNewLine(SplitLines(text)) ?? Environment.NewLine;
            var updates = Overrides
                .Select(over => new IniUpdate(over.Section, over.Key, over.Value))
                .ToList();
            var mergedText = ApplyUpdates(text, newline, updates, out _);
            var mergedBytes = Encode(mergedText, hasBom);
            var mergedHash = GameModFileOps.Sha256Hex(mergedBytes);
            var changed = !GameModFileOps.HashEquals(currentHash, mergedHash);

            if (!state.Enabled)
            {
                // Keep the untouched settings before changing anything.
                if (!TryEnsureBackup(currentBytes, currentHash, out var backupName, out var backupSaveError))
                    return Done(GameModOutcome.Failed, backupSaveError);

                state.Enabled = true;
                state.ConfigPath = ConfigPath;
                state.BackupFileName = backupName;
                state.OriginalSha256 = currentHash;
                state.AppliedSha256 = changed ? null : currentHash;
                state.FirstAppliedUtc = DateTime.UtcNow;
                state.LastChangedUtc = state.FirstAppliedUtc;

                if (!TrySaveState(state, out var stateSaveError))
                    return Done(GameModOutcome.Failed,
                        "The original settings were saved, but the performance-mode record couldn't be saved: " +
                        stateSaveError);

                if (!changed)
                    return Done(GameModOutcome.AlreadyApplied, "Performance mode is already applied.");

                if (!TryWriteBytesVerified(mergedBytes, ConfigPath, mergedHash, out var writeError))
                {
                    // If the game file is still untouched, put the record back to off so the toggle
                    // doesn't claim something happened that didn't.
                    if (GameModFileOps.HashEquals(GameModFileOps.TryHash(ConfigPath), currentHash))
                    {
                        state.Enabled = false;
                        state.AppliedSha256 = null;
                        state.LastChangedUtc = DateTime.UtcNow;
                        TrySaveState(state, out _);
                    }

                    return Done(GameModOutcome.Failed, "Couldn't write Rocket League's settings file: " + writeError);
                }

                state.AppliedSha256 = mergedHash;
                state.LastChangedUtc = DateTime.UtcNow;
                if (!TrySaveState(state, out var updateError))
                    return Done(GameModOutcome.Failed,
                        "Performance mode was applied, but the record couldn't be updated: " + updateError);

                return Done(GameModOutcome.Applied,
                    "Performance mode applied. Your resolution and other personal settings were kept.");
            }

            if (state.Enabled &&
                !GameModFileOps.HashEquals(currentHash, state.AppliedSha256) &&
                !GameModFileOps.HashEquals(currentHash, state.OriginalSha256))
            {
                // The game or the player changed the settings file after the last apply. Rebuild
                // the saved baseline from the newer file so turning performance mode off later
                // keeps newer personal settings, and also keeps the new value of any optimization
                // key the player changed while performance mode was on. The optimization values
                // still win while performance mode is active.
                if (!TryGetBackupPath(state, out var oldBackupPath, out var oldBackupError))
                    return Done(GameModOutcome.Failed, oldBackupError);

                if (!TryReadBytes(oldBackupPath, out var oldBackupBytes, out var oldBackupReadError))
                    return Done(GameModOutcome.Failed,
                        "Couldn't read the saved original settings: " + oldBackupReadError);

                if (!TryDecode(oldBackupBytes, out var oldBackupText, out _, out var oldBackupDecodeError))
                    return Done(GameModOutcome.Failed,
                        "The saved original settings couldn't be read: " + oldBackupDecodeError);

                var baselineUpdates = BuildBaselineUpdates(ReadValues(text), ReadValues(oldBackupText));
                var baselineText = ApplyUpdates(text, newline, baselineUpdates, out _);
                var baselineBytes = Encode(baselineText, hasBom);
                var baselineHash = GameModFileOps.Sha256Hex(baselineBytes);
                if (!TryEnsureBackup(baselineBytes, baselineHash, out var baselineBackupName,
                        out var baselineBackupError))
                    return Done(GameModOutcome.Failed, baselineBackupError);

                state.BackupFileName = baselineBackupName;
                state.OriginalSha256 = baselineHash;
            }

            state.ConfigPath = ConfigPath;
            if (!changed)
            {
                if (!GameModFileOps.HashEquals(state.AppliedSha256, currentHash))
                {
                    state.AppliedSha256 = currentHash;
                    state.LastChangedUtc = DateTime.UtcNow;
                    if (!TrySaveState(state, out var saveError))
                        return Done(GameModOutcome.Failed,
                            "Performance mode is applied, but the record couldn't be updated: " + saveError);
                }

                return Done(GameModOutcome.AlreadyApplied, "Performance mode is already applied.");
            }

            if (!TryWriteBytesVerified(mergedBytes, ConfigPath, mergedHash, out var updateWriteError))
                return Done(GameModOutcome.Failed,
                    "Couldn't write Rocket League's settings file: " + updateWriteError);

            state.AppliedSha256 = mergedHash;
            state.LastChangedUtc = DateTime.UtcNow;
            if (!TrySaveState(state, out var stateError))
                return Done(GameModOutcome.Failed,
                    "Performance mode was applied, but the record couldn't be updated: " + stateError);

            return Done(GameModOutcome.Applied,
                "Performance mode applied. Your resolution and other personal settings were kept.");
        }

        private GameModResult RestoreCore(PerformanceModeState state)
        {
            if (!state.Enabled)
                return Done(GameModOutcome.AlreadyOriginal, "Performance mode is already off.");

            if (!TryGetBackupPath(state, out var backupPath, out var backupError))
                return Done(GameModOutcome.Failed, backupError);

            if (!File.Exists(ConfigPath))
                return Done(GameModOutcome.Conflict,
                    "Rocket League's settings file wasn't found, so the saved original was kept.");

            if (!TryReadBytes(ConfigPath, out var currentBytes, out var readError))
                return Done(GameModOutcome.Failed, "Couldn't read Rocket League's settings file: " + readError);

            if (!TryReadBytes(backupPath, out var originalBytes, out var backupReadError))
                return Done(GameModOutcome.Failed, "Couldn't read the saved original settings: " + backupReadError);

            if (!GameModFileOps.HashEquals(GameModFileOps.Sha256Hex(originalBytes), state.OriginalSha256))
                return Done(GameModOutcome.Failed,
                    "The saved original settings backup changed or is damaged, so nothing was changed.");

            var currentHash = GameModFileOps.Sha256Hex(currentBytes);

            if (GameModFileOps.HashEquals(currentHash, state.OriginalSha256))
            {
                state.Enabled = false;
                state.AppliedSha256 = null;
                state.LastChangedUtc = DateTime.UtcNow;
                if (!TrySaveState(state, out var saveError))
                    return Done(GameModOutcome.Failed,
                        "The original settings are already back, but the record couldn't be updated: " + saveError);

                return Done(GameModOutcome.AlreadyOriginal, "The original settings are already back.");
            }

            if (GameModFileOps.HashEquals(currentHash, state.AppliedSha256))
            {
                if (!TryWriteBytesVerified(originalBytes, ConfigPath, state.OriginalSha256, out var writeError))
                    return Done(GameModOutcome.Failed,
                        "Couldn't restore Rocket League's settings file: " + writeError);

                state.Enabled = false;
                state.AppliedSha256 = null;
                state.LastChangedUtc = DateTime.UtcNow;
                if (!TrySaveState(state, out var saveError))
                    return Done(GameModOutcome.Failed,
                        "The original settings were restored, but the record couldn't be updated: " + saveError);

                return Done(GameModOutcome.Restored, "Original settings restored.");
            }

            // The game or the player changed the settings file while performance mode was on. Put
            // back only the optimization keys, keeping the newer personal settings and formatting.
            if (!TryDecode(currentBytes, out var currentText, out var currentBom, out var currentDecodeError))
                return Done(GameModOutcome.Failed, currentDecodeError);

            if (!TryDecode(originalBytes, out var originalText, out _, out var originalDecodeError))
                return Done(GameModOutcome.Failed,
                    "The saved original settings couldn't be read: " + originalDecodeError);

            // Keep any optimization value the player changed while performance mode was on as
            // their new normal value, while restoring the optimization keys they didn't touch.
            var updates = BuildBaselineUpdates(ReadValues(currentText), ReadValues(originalText));
            var newline = DetectNewLine(SplitLines(currentText)) ?? Environment.NewLine;
            var restoredText = ApplyUpdates(currentText, newline, updates, out var changed);
            if (changed)
            {
                var restoredBytes = Encode(restoredText, currentBom);
                var restoredHash = GameModFileOps.Sha256Hex(restoredBytes);
                if (!TryWriteBytesVerified(restoredBytes, ConfigPath, restoredHash, out var writeError))
                    return Done(GameModOutcome.Failed,
                        "Couldn't restore Rocket League's settings file: " + writeError);
            }

            state.Enabled = false;
            state.AppliedSha256 = null;
            state.LastChangedUtc = DateTime.UtcNow;
            if (!TrySaveState(state, out var stateError))
                return Done(GameModOutcome.Failed,
                    "The original performance settings were restored, but the record couldn't be updated: " +
                    stateError);

            return changed
                ? Done(GameModOutcome.Restored, "Performance mode turned off. Your other settings were kept.")
                : Done(GameModOutcome.AlreadyOriginal, "The original performance settings are already back.");
        }

        // ---- Settings-file merging ------------------------------------------------------------------

        private sealed class IniLine
        {
            public IniLine(string text, string ending)
            {
                Text = text;
                Ending = ending;
            }

            public string Text { get; }
            public string Ending { get; }
        }

        private sealed class IniUpdate
        {
            public IniUpdate(string section, string key, string? value)
            {
                Section = section;
                Key = key;
                Value = value;
            }

            public string Section { get; }
            public string Key { get; }
            public string? Value { get; set; }
            public bool Found { get; set; }
        }

        private static List<IniLine> SplitLines(string text)
        {
            var lines = new List<IniLine>();
            var i = 0;
            while (i < text.Length)
            {
                var start = i;
                while (i < text.Length && text[i] != '\r' && text[i] != '\n')
                    i++;

                var content = text.Substring(start, i - start);
                var ending = string.Empty;
                if (i < text.Length)
                {
                    if (text[i] == '\r')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '\n')
                        {
                            ending = "\r\n";
                            i += 2;
                        }
                        else
                        {
                            ending = "\r";
                            i++;
                        }
                    }
                    else
                    {
                        ending = "\n";
                        i++;
                    }
                }

                lines.Add(new IniLine(content, ending));
            }

            return lines;
        }

        private static string? DetectNewLine(List<IniLine> lines)
        {
            foreach (var line in lines)
            {
                if (line.Ending.Length > 0)
                    return line.Ending;
            }

            return null;
        }

        private static bool TryDecode(byte[] bytes, out string text, out bool hasBom, out string error)
        {
            text = string.Empty;
            error = string.Empty;
            hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

            try
            {
                text = StrictUtf8.GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
                return true;
            }
            catch (DecoderFallbackException)
            {
                error = "Rocket League's settings file isn't valid UTF-8 text, so it was left alone.";
                return false;
            }
        }

        private static byte[] Encode(string text, bool withBom)
        {
            var body = StrictUtf8.GetBytes(text);
            if (!withBom)
                return body;

            var result = new byte[body.Length + 3];
            result[0] = 0xEF;
            result[1] = 0xBB;
            result[2] = 0xBF;
            Buffer.BlockCopy(body, 0, result, 3, body.Length);
            return result;
        }

        // Replaces only the listed section/key values. Everything else - order, comments, spelling,
        // line endings, encoding and every personal setting - is kept exactly as it was.
        private static string ApplyUpdates(string text, string defaultNewLine,
            IReadOnlyList<IniUpdate> updates, out bool changed)
        {
            var lines = SplitLines(text);
            var lineNewLine = DetectNewLine(lines) ?? defaultNewLine;
            var updatesBySection = new Dictionary<string, List<IniUpdate>>(StringComparer.OrdinalIgnoreCase);
            foreach (var update in updates)
            {
                if (!updatesBySection.TryGetValue(update.Section, out var list))
                {
                    list = new List<IniUpdate>();
                    updatesBySection[update.Section] = list;
                }

                list.Add(update);
            }

            var output = new List<IniLine>(lines.Count + updates.Count);
            string? currentSection = null;

            void FlushSection()
            {
                if (currentSection == null ||
                    !updatesBySection.TryGetValue(currentSection, out var sectionUpdates))
                    return;

                var missing = new List<IniLine>();
                foreach (var update in sectionUpdates)
                {
                    if (update.Found || update.Value == null)
                        continue;

                    missing.Add(new IniLine(update.Key + "=" + update.Value, lineNewLine));
                    update.Found = true;
                }

                if (missing.Count == 0)
                    return;

                // Keep new keys with the existing keys, before any trailing blank lines before the
                // next section header.
                var insertAt = output.Count;
                while (insertAt > 0 && string.IsNullOrWhiteSpace(output[insertAt - 1].Text))
                    insertAt--;

                if (insertAt > 0 && output[insertAt - 1].Ending.Length == 0)
                    output[insertAt - 1] = new IniLine(output[insertAt - 1].Text, lineNewLine);

                output.InsertRange(insertAt, missing);
            }

            foreach (var line in lines)
            {
                var trimmed = line.Text.Trim();
                if (trimmed.Length >= 2 && trimmed.StartsWith('[') && trimmed.EndsWith(']'))
                {
                    FlushSection();
                    currentSection = trimmed.Substring(1, trimmed.Length - 2).Trim();
                    output.Add(line);
                    continue;
                }

                if (currentSection != null &&
                    updatesBySection.TryGetValue(currentSection, out var sectionUpdates) &&
                    trimmed.Length > 0 && !trimmed.StartsWith(';') && !trimmed.StartsWith('#'))
                {
                    var equals = line.Text.IndexOf('=');
                    if (equals > 0)
                    {
                        var key = line.Text.Substring(0, equals).Trim();
                        IniUpdate? match = null;
                        foreach (var update in sectionUpdates)
                        {
                            if (string.Equals(update.Key, key, StringComparison.OrdinalIgnoreCase))
                            {
                                match = update;
                                break;
                            }
                        }

                        if (match != null)
                        {
                            match.Found = true;
                            if (match.Value == null)
                                continue; // remove the key (the original didn't have it)

                            var currentValue = line.Text.Substring(equals + 1).Trim();
                            output.Add(string.Equals(currentValue, match.Value, StringComparison.Ordinal)
                                ? line
                                : new IniLine(line.Text.Substring(0, equals + 1) + match.Value, line.Ending));
                            continue;
                        }
                    }
                }

                output.Add(line);
            }

            FlushSection();

            // Sections that weren't in the file at all are added at the end.
            var missingSections = new List<(string Section, List<IniUpdate> Updates)>();
            foreach (var update in updates)
            {
                if (update.Found || update.Value == null)
                    continue;

                var group = missingSections.FindIndex(item =>
                    string.Equals(item.Section, update.Section, StringComparison.OrdinalIgnoreCase));
                if (group < 0)
                {
                    group = missingSections.Count;
                    missingSections.Add((update.Section, new List<IniUpdate>()));
                }

                missingSections[group].Updates.Add(update);
            }

            if (missingSections.Count > 0)
            {
                if (output.Count > 0 && output[^1].Ending.Length == 0)
                    output[^1] = new IniLine(output[^1].Text, lineNewLine);

                if (output.Count > 0 && !string.IsNullOrWhiteSpace(output[^1].Text))
                    output.Add(new IniLine(string.Empty, lineNewLine));

                for (var i = 0; i < missingSections.Count; i++)
                {
                    var (section, sectionUpdates) = missingSections[i];
                    if (i > 0)
                        output.Add(new IniLine(string.Empty, lineNewLine));

                    output.Add(new IniLine("[" + section + "]", lineNewLine));
                    foreach (var update in sectionUpdates)
                    {
                        output.Add(new IniLine(update.Key + "=" + update.Value, lineNewLine));
                        update.Found = true;
                    }
                }
            }

            var result = new StringBuilder(text.Length);
            foreach (var line in output)
            {
                result.Append(line.Text);
                result.Append(line.Ending);
            }

            var updated = result.ToString();
            changed = !string.Equals(updated, text, StringComparison.Ordinal);
            return updated;
        }

        private static int CountChangedOverrides(
            Dictionary<string, Dictionary<string, string>> values)
        {
            var changed = 0;
            foreach (var over in Overrides)
            {
                if (!values.TryGetValue(over.Section, out var sectionValues) ||
                    !sectionValues.TryGetValue(over.Key, out var value) ||
                    !string.Equals(value, over.Value, StringComparison.Ordinal))
                    changed++;
            }

            return changed;
        }

        // Builds the values that should be in the file when performance mode is turned off. Keys
        // that still hold the optimization value go back to their saved original value. Keys the
        // player or game changed to something else keep that newer value: optimization mode still
        // overrides them while active, but turning it off does not throw the change away.
        private static List<IniUpdate> BuildBaselineUpdates(
            Dictionary<string, Dictionary<string, string>> currentValues,
            Dictionary<string, Dictionary<string, string>> originalValues)
        {
            var updates = new List<IniUpdate>(Overrides.Length);
            foreach (var over in Overrides)
            {
                string? originalValue = null;
                if (originalValues.TryGetValue(over.Section, out var sectionValues) &&
                    sectionValues.TryGetValue(over.Key, out var found))
                    originalValue = found;

                var baselineValue = originalValue;
                if (!currentValues.TryGetValue(over.Section, out var currentSection) ||
                    !currentSection.TryGetValue(over.Key, out var currentValue))
                {
                    // The newest file doesn't have this optimization key; keep it removed when
                    // performance mode is turned off.
                    baselineValue = null;
                }
                else if (!string.Equals(currentValue, over.Value, StringComparison.Ordinal))
                {
                    baselineValue = currentValue;
                }

                updates.Add(new IniUpdate(over.Section, over.Key, baselineValue));
            }

            return updates;
        }

        private static Dictionary<string, Dictionary<string, string>> ReadValues(string text)
        {
            var values = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            string? section = null;
            foreach (var line in SplitLines(text))
            {
                var trimmed = line.Text.Trim();
                if (trimmed.Length >= 2 && trimmed.StartsWith('[') && trimmed.EndsWith(']'))
                {
                    section = trimmed.Substring(1, trimmed.Length - 2).Trim();
                    if (!values.ContainsKey(section))
                        values[section] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    continue;
                }

                if (section == null || trimmed.Length == 0 || trimmed.StartsWith(';') ||
                    trimmed.StartsWith('#'))
                    continue;

                var equals = trimmed.IndexOf('=');
                if (equals <= 0)
                    continue;

                var key = trimmed.Substring(0, equals).Trim();
                var value = trimmed.Substring(equals + 1).Trim();
                values[section][key] = value;
            }

            return values;
        }

        // ---- State, backups and locks ---------------------------------------------------------------

        private bool TryLoadState(out PerformanceModeState state, out string error)
        {
            state = new PerformanceModeState();
            error = string.Empty;

            var path = StatePath;
            var backupPath = path + ".bak";
            if (!File.Exists(path) && !File.Exists(backupPath))
                return true;

            PerformanceModeState? loaded = null;
            string? problem = null;
            if (!TryReadState(path, out loaded, out problem))
                TryReadState(backupPath, out loaded, out _);

            if (loaded == null)
            {
                KeepDamagedCopy(path);
                error = "The performance-mode record is damaged and no usable copy was found" +
                        (problem != null ? $" ({problem})" : string.Empty) +
                        ". Nothing was changed. Copy kept as " + StateFileName + ".damaged-*.";
                return false;
            }

            state = loaded;
            return true;
        }

        private bool TrySaveState(PerformanceModeState state, out string error)
        {
            error = string.Empty;
            var tempPath = StatePath + ".tmp";
            try
            {
                state.Version = PerformanceModeState.CurrentVersion;
                Directory.CreateDirectory(_dataDirectory);
                var json = JsonSerializer.Serialize(state, JsonOptions);
                using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, Utf8NoBom))
                {
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(true);
                }

                if (!TryReadState(tempPath, out _, out var readBackProblem))
                {
                    error = "The record didn't read back correctly: " + readBackProblem;
                    return false;
                }

                if (File.Exists(StatePath))
                {
                    try { File.Copy(StatePath, StatePath + ".bak", overwrite: true); }
                    catch { /* the .bak is a bonus */ }
                }

                File.Move(tempPath, StatePath, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                GameModFileOps.TryDelete(tempPath);
            }
        }

        private static bool TryReadState(string path, out PerformanceModeState? state, out string? problem)
        {
            state = null;
            problem = null;

            try
            {
                if (!File.Exists(path))
                {
                    problem = "file not found";
                    return false;
                }

                var parsed = JsonSerializer.Deserialize<PerformanceModeState>(File.ReadAllText(path), JsonOptions);
                if (parsed == null)
                {
                    problem = "empty file";
                    return false;
                }

                if (parsed.Version > PerformanceModeState.CurrentVersion)
                {
                    problem = $"written by a newer version of R_L_L (record version {parsed.Version})";
                    return false;
                }

                if (!ValidateState(parsed, out var invalid))
                {
                    problem = invalid;
                    return false;
                }

                state = parsed;
                return true;
            }
            catch (Exception ex)
            {
                problem = ex.Message;
                return false;
            }
        }

        private static bool ValidateState(PerformanceModeState state, out string error)
        {
            error = string.Empty;
            if (!state.Enabled)
                return true;

            if (!IsPlainFileName(state.BackupFileName))
            {
                error = "the saved backup name isn't valid";
                return false;
            }

            if (!IsSha256(state.OriginalSha256))
            {
                error = "the recorded original hash isn't valid";
                return false;
            }

            if (state.AppliedSha256 != null && !IsSha256(state.AppliedSha256))
            {
                error = "the recorded applied hash isn't valid";
                return false;
            }

            return true;
        }

        private static bool IsPlainFileName(string? name) =>
            !string.IsNullOrWhiteSpace(name) &&
            string.Equals(name, Path.GetFileName(name), StringComparison.Ordinal) &&
            name != "." && name != ".." &&
            name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            !name.Contains('/') && !name.Contains('\\');

        private static bool IsSha256(string? value)
        {
            if (value == null || value.Length != 64)
                return false;

            foreach (var c in value)
            {
                if (!Uri.IsHexDigit(c))
                    return false;
            }

            return true;
        }

        private bool TryGetBackupPath(PerformanceModeState state, out string backupPath, out string error)
        {
            backupPath = string.Empty;
            error = string.Empty;

            if (!IsPlainFileName(state.BackupFileName))
            {
                error = "The performance-mode record has an invalid backup name, so nothing was changed.";
                return false;
            }

            var path = Path.Combine(BackupFolder, state.BackupFileName);
            if (!File.Exists(path))
            {
                error = "The saved original settings backup is missing (" + path + "), so nothing was changed.";
                return false;
            }

            if (!GameModFileOps.HashEquals(GameModFileOps.TryHash(path), state.OriginalSha256))
            {
                error = "The saved original settings backup doesn't match its recorded hash, so nothing was changed.";
                return false;
            }

            backupPath = path;
            return true;
        }

        private bool TryEnsureBackup(byte[] originalBytes, string originalSha, out string backupFileName,
            out string error)
        {
            backupFileName = string.Empty;
            error = string.Empty;

            try
            {
                Directory.CreateDirectory(BackupFolder);
            }
            catch (Exception ex)
            {
                error = "Couldn't create the settings backup folder: " + ex.Message;
                return false;
            }

            var fileName = originalSha + "_" + RelativePath;
            var path = Path.Combine(BackupFolder, fileName);
            if (File.Exists(path))
            {
                if (GameModFileOps.HashEquals(GameModFileOps.TryHash(path), originalSha))
                {
                    backupFileName = fileName;
                    return true;
                }

                // Keep the unrelated file and save this backup under a unique name.
                fileName = originalSha + "_" + Guid.NewGuid().ToString("N")[..8] + "_" + RelativePath;
                path = Path.Combine(BackupFolder, fileName);
            }

            if (!TryWriteBytesVerified(originalBytes, path, originalSha, out var writeError))
            {
                error = "Couldn't save the original settings backup: " + writeError;
                return false;
            }

            backupFileName = fileName;
            return true;
        }

        // Unlike GameModBackup's files inside the game folder, this one is outside it. It still
        // follows the same verified-write pattern so a half-written settings file never happens.
        private static bool TryWriteBytesVerified(byte[] bytes, string destinationPath, string expectedSha256,
            out string error)
        {
            error = string.Empty;
            var tempPath = destinationPath + ".rllmod-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            var destinationExisted = File.Exists(destinationPath);
            var destinationWasReadOnly = false;
            try
            {
                // A read-only settings file (often set to keep the game from rewriting it) can't be
                // replaced directly. Clear the flag, swap the file, and put the flag back afterwards.
                if (destinationExisted)
                {
                    var attributes = File.GetAttributes(destinationPath);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                    {
                        destinationWasReadOnly = true;
                        File.SetAttributes(destinationPath, attributes & ~FileAttributes.ReadOnly);
                    }
                }

                using (var temp = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                           81920, FileOptions.WriteThrough))
                {
                    temp.Write(bytes, 0, bytes.Length);
                    temp.Flush(true);
                }

                if (!GameModFileOps.HashEquals(GameModFileOps.Sha256Hex(tempPath), expectedSha256))
                {
                    error = "The temporary copy didn't read back correctly.";
                    return false;
                }

                if (File.Exists(destinationPath))
                    File.Replace(tempPath, destinationPath, null);
                else
                    File.Move(tempPath, destinationPath);

                if (!GameModFileOps.HashEquals(GameModFileOps.Sha256Hex(destinationPath), expectedSha256))
                {
                    error = "The file didn't verify after it was written.";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (destinationWasReadOnly)
                {
                    try
                    {
                        if (File.Exists(destinationPath))
                        {
                            var attributes = File.GetAttributes(destinationPath);
                            if ((attributes & FileAttributes.ReadOnly) == 0)
                                File.SetAttributes(destinationPath, attributes | FileAttributes.ReadOnly);
                        }
                    }
                    catch
                    {
                        // Best effort; the file content itself was already handled.
                    }
                }

                GameModFileOps.TryDelete(tempPath);
            }
        }

        private static bool TryReadBytes(string path, out byte[] bytes, out string error)
        {
            bytes = Array.Empty<byte>();
            error = string.Empty;
            try
            {
                bytes = File.ReadAllBytes(path);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private FileStream? TryAcquireLock(out string error)
        {
            error = string.Empty;
            try
            {
                return new FileStream(Path.Combine(_dataDirectory, LockFileName), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None, 1);
            }
            catch (IOException)
            {
                error = "Another R_L_L window is changing game files right now. Try again in a moment.";
                return null;
            }
        }

        private static void KeepDamagedCopy(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Copy(path, path + ".damaged-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"), overwrite: false);
            }
            catch
            {
                // Best effort.
            }
        }

        private static GameModResult Done(GameModOutcome outcome, string message) =>
            new(outcome, RelativePath, message);
    }
}
