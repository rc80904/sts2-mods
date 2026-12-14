using System.Buffers;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Platform.Steam;
using MegaCrit.Sts2.Core.Saves;
using Steamworks;

namespace CloudStartupDedup;

[ModInitializer(nameof(Initialize))]
public static class Mod
{
    private const string HarmonyId = "local.CloudStartupDedup";
    private const string Tag = "[CloudStartupDedup]";
    private static readonly Regex RunHistoryPath = new(
        @"\A(?:modded/)?profile[1-3]/saves/history/[0-9]+\.run\z",
        RegexOptions.CultureInvariant);

    private static int _checked;
    private static int _skipped;
    private static int _warned;

    public static void Initialize()
    {
        var harmony = new Harmony(HarmonyId);
        try
        {
            var file = AccessTools.Method(typeof(CloudSaveStore), nameof(CloudSaveStore.OverwriteCloudWithLocal),
                [typeof(string), typeof(bool)]) ?? throw new MissingMethodException("CloudSaveStore.OverwriteCloudWithLocal");
            var startup = AccessTools.Method(typeof(SaveManager), nameof(SaveManager.OverwriteCloudWithLocal),
                Type.EmptyTypes) ?? throw new MissingMethodException("SaveManager.OverwriteCloudWithLocal");
            if (file.ReturnType != typeof(Task) || startup.ReturnType != typeof(Task))
                throw new NotSupportedException("The save methods no longer return Task.");
            harmony.Patch(file, prefix: new HarmonyMethod(typeof(Mod), nameof(BeforeOverwriteFile)));
            harmony.Patch(startup, prefix: new HarmonyMethod(typeof(Mod), nameof(BeforeOverwriteAll)),
                postfix: new HarmonyMethod(typeof(Mod), nameof(AfterOverwriteAll)));
            Log.Info($"{Tag} Ready.");
        }
        catch (Exception error)
        {
            harmony.UnpatchAll(HarmonyId);
            Log.Warn($"{Tag} Disabled: {error.Message}");
        }
    }

    private static bool BeforeOverwriteFile(CloudSaveStore __instance, string path, bool forgetImmediately, ref Task __result)
    {
        if (__instance.CloudStore is not SteamRemoteSaveStore steam) return true;
        try
        {
            string name = steam.CanonicalizePath(path);
            if (!RunHistoryPath.IsMatch(name) || steam.HasUserEnabledCloudSync()) return true;
            Interlocked.Increment(ref _checked);
            if (!steam.FileExists(path) || steam.IsFilePersisted(path) == forgetImmediately) return true;

            string localPath = ProjectSettings.GlobalizePath(__instance.LocalStore.GetFullPath(path));
            var local = new FileInfo(localPath);
            if (!local.Exists) return true;
            int length = steam.GetFileSize(path);
            // Leave unusually large, empty or incomplete files to the game's existing error handling.
            if (length <= 0 || length > 5 * 1024 * 1024 || local.Length != length) return true;
            if (!MatchesBytes(name, local.FullName, length)) return true;

            Interlocked.Increment(ref _skipped);
            __result = Task.CompletedTask;
            return false;
        }
        catch (Exception error)
        {
            if (Interlocked.Exchange(ref _warned, 1) == 0)
                Log.Warn($"{Tag} A comparison failed; keeping the game's normal write: {error.GetType().Name}: {error.Message}");
            return true;
        }
    }

    private static bool MatchesBytes(string steamName, string localPath, int length)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(checked(length * 2));
        try
        {
            if (SteamRemoteStorage.FileRead(steamName, buffer, length) != length) return false;
            using var local = File.OpenRead(localPath);
            if (local.Length != length) return false;
            var actual = buffer.AsSpan(length, length);
            local.ReadExactly(actual);
            return buffer.AsSpan(0, length).SequenceEqual(actual);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void BeforeOverwriteAll(out (long Started, int Checked, int Skipped) __state) =>
        __state = (Stopwatch.GetTimestamp(), _checked, _skipped);

    private static void AfterOverwriteAll(ref Task __result, (long Started, int Checked, int Skipped) __state) =>
        __result = Report(__result, __state);

    private static async Task Report(Task original, (long Started, int Checked, int Skipped) state)
    {
        try { await original; }
        finally
        {
            Log.Info($"{Tag} Startup cache phase: {Stopwatch.GetElapsedTime(state.Started).TotalMilliseconds:F0} ms, " +
                $"checked {_checked - state.Checked}, skipped {_skipped - state.Skipped} identical run histories.");
        }
    }
}
