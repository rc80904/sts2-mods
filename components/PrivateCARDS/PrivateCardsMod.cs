using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace PrivateCARDS;

/// <summary>
/// 拦截 AtlasManager.GetSprite("card_atlas", ...)，将打包进 PrivateCARDS.pck 的卡图
/// 从原版小图图集切片重定向到高精度 portrait 资源并包装为 AtlasTexture，使手牌/牌组小卡面与详情大图一致。
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class PrivateCardsMod
{
    private const string ModId = "PrivateCARDS";
    private const string IndexPath = "res://private_cards_index.txt";

    private static readonly object SyncLock = new();
    private static Dictionary<string, string>? _cardMap;
    private static readonly Dictionary<string, AtlasTexture?> AtlasCache = new(StringComparer.OrdinalIgnoreCase);

    public static void Initialize()
    {
        MethodInfo? getSprite = AccessTools.Method(typeof(AtlasManager), "GetSprite", [typeof(string), typeof(string)]);
        if (getSprite is null)
        {
            Log.Warn($"[{ModId}] Could not locate AtlasManager.GetSprite(string, string).");
            return;
        }

        var harmony = new Harmony(ModId);
        harmony.Patch(
            getSprite,
            prefix: new HarmonyMethod(typeof(PrivateCardsMod), nameof(GetSpritePrefix)));

        MethodInfo? hasSprite = AccessTools.Method(typeof(AtlasManager), "HasSprite", [typeof(string), typeof(string)]);
        if (hasSprite is not null)
        {
            harmony.Patch(
                hasSprite,
                prefix: new HarmonyMethod(typeof(PrivateCardsMod), nameof(HasSpritePrefix)));
        }

        Log.Info($"[{ModId}] AtlasManager.GetSprite patch armed.");
    }

    private static Dictionary<string, string> EnsureCardMap()
    {
        if (_cardMap is not null)
        {
            return _cardMap;
        }

        lock (SyncLock)
        {
            if (_cardMap is not null)
            {
                return _cardMap;
            }

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Godot.FileAccess.FileExists(IndexPath))
            {
                using var fa = Godot.FileAccess.Open(IndexPath, Godot.FileAccess.ModeFlags.Read);
                if (fa is not null)
                {
                    string content = fa.GetAsText();
                    foreach (string rawLine in content.Split('\n'))
                    {
                        string line = rawLine.Trim();
                        if (string.IsNullOrEmpty(line))
                        {
                            continue;
                        }

                        int sep = line.IndexOf('|');
                        if (sep > 0 && sep + 1 < line.Length)
                        {
                            string key = line[..sep].Trim();
                            string resPath = line[(sep + 1)..].Trim();
                            map[key] = resPath;
                        }
                        else
                        {
                            map[line] = $"res://images/packed/card_portraits/{line}.png";
                        }
                    }
                }
            }

            Log.Info($"[{ModId}] Loaded {map.Count} custom card_atlas redirects.");
            _cardMap = map;
            return _cardMap;
        }
    }

    private static string NormalizeSpriteKey(string spriteName)
    {
        string key = spriteName.Trim().TrimStart('/');
        if (key.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            key = key[..^4];
        }
        else if (key.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
        {
            key = key[..^5];
        }
        return key;
    }

    public static bool HasSpritePrefix(string atlasName, string spriteName, ref bool __result)
    {
        if (!string.Equals(atlasName, "card_atlas", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(spriteName))
        {
            return true;
        }

        Dictionary<string, string> map = EnsureCardMap();
        string key = NormalizeSpriteKey(spriteName);
        if (map.ContainsKey(key))
        {
            __result = true;
            return false;
        }
        return true;
    }

    public static bool GetSpritePrefix(string atlasName, string spriteName, ref AtlasTexture? __result)
    {
        if (!string.Equals(atlasName, "card_atlas", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(spriteName))
        {
            return true;
        }

        Dictionary<string, string> map = EnsureCardMap();
        string key = NormalizeSpriteKey(spriteName);
        if (!map.TryGetValue(key, out string? resPath))
        {
            return true;
        }

        lock (SyncLock)
        {
            if (AtlasCache.TryGetValue(key, out AtlasTexture? cached))
            {
                if (cached is null)
                {
                    return true;
                }
                __result = cached;
                return false;
            }
        }

        Texture2D? loaded = ResourceLoader.Load<Texture2D>(resPath);
        if (loaded is null && resPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            loaded = ResourceLoader.Load<Texture2D>(resPath[..^4] + ".webp");
        }

        AtlasTexture? atlasTex = null;
        if (loaded is not null)
        {
            atlasTex = new AtlasTexture
            {
                Atlas = loaded,
                Region = new Rect2(0, 0, loaded.GetWidth(), loaded.GetHeight()),
            };
        }

        lock (SyncLock)
        {
            AtlasCache[key] = atlasTex;
        }

        if (atlasTex is not null)
        {
            __result = atlasTex;
            return false;
        }

        return true;
    }
}
