using System.Collections.Concurrent;
using System.Text.Json;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;

namespace RelicCompatibility;

[ModInitializer(nameof(Initialize))]
public static class AncientIcons
{
    private const string ModId = "relic_correct_Ver.1.1";
    private const string AtlasRoot = "res://images/atlases/";
    private const string IconPrefix = AtlasRoot + "relic_atlas.sprites/";
    private const string SpriteSuffix = ".tres";

    private static readonly OriginalAtlas Icons = new("relic_atlas", "9b0d72cf095fb31862c28656d62b697f");
    private static readonly OriginalAtlas Outlines = new("relic_outline_atlas", "2dc174faa3bc5a43922b0d25cdfa2564");

    public static void Initialize()
    {
        var harmony = new Harmony(ModId);
        harmony.Patch(AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.Icon)),
            postfix: new HarmonyMethod(typeof(AncientIcons), nameof(RepairIcon)) { priority = Priority.Last - 1 });
        harmony.Patch(AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.IconOutline)),
            postfix: new HarmonyMethod(typeof(AncientIcons), nameof(RepairOutline)) { priority = Priority.Last - 1 });
    }

    private static void RepairIcon(RelicModel __instance, ref Texture2D __result) => Repair(__instance, Icons, ref __result);

    private static void RepairOutline(RelicModel __instance, ref Texture2D __result) => Repair(__instance, Outlines, ref __result);

    private static void Repair(RelicModel relic, OriginalAtlas original, ref Texture2D result)
    {
        if (result is not AtlasTexture { Atlas: { } atlas } icon || !original.UsesSharedPage(atlas)
            || relic.GetType().Assembly != typeof(RelicModel).Assembly || relic.Rarity != RelicRarity.Ancient)
        {
            return;
        }

        string path = relic.PackedIconPath;
        if (path.StartsWith(IconPrefix, StringComparison.Ordinal) && path.EndsWith(SpriteSuffix, StringComparison.Ordinal))
        {
            string sprite = path[IconPrefix.Length..^SpriteSuffix.Length];
            result = original.GetReplacement(sprite, icon) ?? result;
        }
    }

    private sealed class OriginalAtlas(string name, string resourceHash)
    {
        private const string ImportedRoot = "res://.godot/imported/";
        private static readonly JsonSerializerOptions SheetOptions = new() { PropertyNameCaseInsensitive = true };
        private readonly Lazy<Sheet?> _sheet = new(() => LoadSheet(name));
        private readonly Lazy<Texture2D?> _texture = new(() => LoadOriginalTexture(OriginalPath(name, resourceHash)));
        private readonly ConcurrentDictionary<string, AtlasTexture> _cache = new(StringComparer.Ordinal);
        private readonly string _sharedPath = AtlasRoot + name + ".png";
        private readonly string _legacyPath = ImportedRoot + name + ".png-" + resourceHash + ".ctex";
        private readonly string _originalPath = OriginalPath(name, resourceHash);

        public bool UsesSharedPage(Texture2D texture) => texture.ResourcePath == _sharedPath
            || texture.ResourcePath == _legacyPath || texture.ResourcePath == _originalPath;

        public AtlasTexture? GetReplacement(string name, AtlasTexture current)
        {
            Sheet? sheet = _sheet.Value;
            if (sheet is null || !sheet.Sprites.TryGetValue(name + ".png", out TpSheetSprite? sprite))
            {
                return null;
            }

            Rect2 region = ToRect(sprite.Region);
            Rect2 margin = ToRect(sprite.Margin);
            if (current.Region == region && current.Margin == margin && current.Atlas.GetSize() == sheet.Size)
            {
                return null;
            }

            Texture2D? texture = _texture.Value;
            if (texture is null || texture.GetSize() != sheet.Size)
            {
                return null;
            }

            return _cache.GetOrAdd(name, _ => new AtlasTexture { Atlas = texture, Region = region, Margin = margin });
        }

        private static string OriginalPath(string name, string hash) => ImportedRoot + name + ".png-" + hash + ".bptc.ctex";

        private static Texture2D? LoadOriginalTexture(string path)
        {
            if (ResourceLoader.Exists(path) && ResourceLoader.Load<Texture2D>(path) is { } texture)
            {
                Log.Info($"[{ModId}] Restoring ancient relic sprites from {path}.");
                return texture;
            }

            Log.Warn($"[{ModId}] Could not load the original texture at {path}.");
            return null;
        }

        private static Sheet? LoadSheet(string name)
        {
            string path = AtlasRoot + name + ".tpsheet";
            try
            {
                if (Godot.FileAccess.FileExists(path))
                {
                    var metadata = JsonSerializer.Deserialize<TpSheetData>(Godot.FileAccess.GetFileAsString(path), SheetOptions);
                    if (metadata?.Textures is [var page] && page.Image == name + ".png")
                    {
                        var sprites = page.Sprites.ToDictionary(sprite => sprite.Filename, StringComparer.Ordinal);
                        return new Sheet(new Vector2(page.Size.W, page.Size.H), sprites);
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                Log.Warn($"[{ModId}] Could not read {path}: {ex.Message}");
                return null;
            }

            Log.Warn($"[{ModId}] Missing current atlas metadata at {path}.");
            return null;
        }

        private static Rect2 ToRect(TpSheetRect rect) => new(rect.X, rect.Y, rect.W, rect.H);

        private sealed record Sheet(Vector2 Size, Dictionary<string, TpSheetSprite> Sprites);
    }
}
