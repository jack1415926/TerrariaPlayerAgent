using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TerrariaPlayerAgent.Common;

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParseHex(string? text, out RgbColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6) return false;
        if (!byte.TryParse(s[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) ||
            !byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) ||
            !byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            return false;
        color = new RgbColor(r, g, b);
        return true;
    }

    public void Write(BinaryWriter writer)
    {
        writer.Write(R);
        writer.Write(G);
        writer.Write(B);
    }

    public static RgbColor Read(BinaryReader reader) =>
        new(reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
}

// Pure C# authoritative appearance model for AI companions.
// Zero Terraria/XNA dependency so wire serialization, validation, template JSON,
// and legacy fallback rules can be verified directly in Unit.SelfCheck.
public readonly record struct CompanionAppearance(
    string Name,
    int SkinVariant,
    int Hair,
    RgbColor HairColor,
    RgbColor EyeColor,
    RgbColor SkinColor,
    RgbColor ShirtColor,
    RgbColor UnderShirtColor,
    RgbColor PantsColor,
    RgbColor ShoeColor)
{
    public const byte WireVersion = 1;
    public const int ProfileVersion = 1;
    public const int MaxNameLength = 20;
    public const int VanillaHairCount = 165;
    public const string DefaultName = "Agent Demo";

    // Matches Terraria 1.4.4.9 UICharacterCreation._validClothStyles (5 male + 5 female, excluding DisplayDoll 10/11).
    public static readonly int[] ValidClothStyles = [0, 2, 1, 3, 8, 4, 6, 5, 7, 9];

    // Matches Terraria PlayerVariantID.Sets.Male for ValidClothStyles.
    public static readonly int[] MaleClothStyles = [0, 2, 1, 3, 8];
    public static readonly int[] FemaleClothStyles = [4, 6, 5, 7, 9];

    // Matches Terraria 1.4.4.9 HairstyleUnlocksHelper character-creation vanilla hairstyle IDs (0..50 + 19 extra).
    public static readonly int[] VanillaCreationHairstyles =
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9,
        10, 11, 12, 13, 14, 15, 16, 17, 18, 19,
        20, 21, 22, 23, 24, 25, 26, 27, 28, 29,
        30, 31, 32, 33, 34, 35, 36, 37, 38, 39,
        40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50,
        136, 137, 138, 139, 140, 141, 142, 143, 144,
        147, 148, 149, 150, 151, 154, 155, 157, 158, 161
    ];

    // Exact legacy AI default: vanilla Player hair/skin/eye colors + original DemoPlayerSystem clothing palette.
    public static readonly CompanionAppearance Default = new(
        Name: DefaultName,
        SkinVariant: 0,
        Hair: 0,
        HairColor: new RgbColor(215, 90, 55),
        EyeColor: new RgbColor(105, 90, 75),
        SkinColor: new RgbColor(255, 125, 90),
        ShirtColor: new RgbColor(60, 150, 230),
        UnderShirtColor: new RgbColor(220, 230, 240),
        PantsColor: new RgbColor(45, 55, 85),
        ShoeColor: new RgbColor(70, 65, 55));

    public bool IsMale => IsMaleVariant(SkinVariant);

    public static bool IsValidSkinVariant(int variant) =>
        Array.IndexOf(ValidClothStyles, variant) >= 0;

    public static bool IsMaleVariant(int variant) =>
        Array.IndexOf(MaleClothStyles, variant) >= 0;

    public static string SanitizeNameInput(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new StringBuilder(Math.Min(raw.Length, MaxNameLength));
        foreach (char c in raw)
        {
            if (char.IsControl(c)) continue;
            sb.Append(c);
            if (sb.Length >= MaxNameLength) break;
        }
        return sb.ToString();
    }

    public static bool TryValidateName(string? raw, out string cleaned, out string? error)
    {
        cleaned = SanitizeNameInput(raw).Trim();
        if (cleaned.Length == 0)
        {
            error = "请输入角色名称（1–20 字）。";
            return false;
        }
        if (cleaned.Length > MaxNameLength)
        {
            error = $"角色名称最多 {MaxNameLength} 个字符。";
            return false;
        }
        if (cleaned.StartsWith('/') || cleaned.StartsWith('@'))
        {
            error = "角色名称不能以 / 或 @ 开头。";
            return false;
        }
        error = null;
        return true;
    }

    public bool TryValidate(int maxHairCount, out CompanionAppearance normalized, out string? error)
    {
        normalized = default;
        if (!TryValidateName(Name, out string cleanName, out error))
            return false;
        if (!IsValidSkinVariant(SkinVariant))
        {
            error = $"角色身体风格编号无效（{SkinVariant}）。";
            return false;
        }
        int limit = Math.Max(1, maxHairCount);
        if (Hair < 0 || Hair >= limit)
        {
            error = $"角色发型编号无效（{Hair}）。";
            return false;
        }
        normalized = this with { Name = cleanName };
        error = null;
        return true;
    }

    // Lenient fallback used when restoring saved profiles (e.g. a modded hair pack was unloaded).
    public CompanionAppearance SanitizeForRestore(int maxHairCount)
    {
        string cleanName = TryValidateName(Name, out string validName, out _) ? validName : DefaultName;
        int validVariant = IsValidSkinVariant(SkinVariant) ? SkinVariant : Default.SkinVariant;
        int limit = Math.Max(1, maxHairCount);
        int validHair = Hair >= 0 && Hair < limit ? Hair : Default.Hair;
        return this with { Name = cleanName, SkinVariant = validVariant, Hair = validHair };
    }

    public void Write(BinaryWriter writer)
    {
        writer.Write(WireVersion);
        writer.Write(Name ?? DefaultName);
        writer.Write((byte)SkinVariant);
        writer.Write(Hair);
        HairColor.Write(writer);
        EyeColor.Write(writer);
        SkinColor.Write(writer);
        ShirtColor.Write(writer);
        UnderShirtColor.Write(writer);
        PantsColor.Write(writer);
        ShoeColor.Write(writer);
    }

    public static bool TryRead(BinaryReader reader, out CompanionAppearance appearance, out string? error)
    {
        appearance = default;
        try
        {
            byte version = reader.ReadByte();
            if (version != WireVersion)
            {
                error = $"不支持的外观同步协议版本（v{version}）。";
                return false;
            }
            string name = reader.ReadString();
            int skinVariant = reader.ReadByte();
            int hair = reader.ReadInt32();
            RgbColor hairColor = RgbColor.Read(reader);
            RgbColor eyeColor = RgbColor.Read(reader);
            RgbColor skinColor = RgbColor.Read(reader);
            RgbColor shirtColor = RgbColor.Read(reader);
            RgbColor underShirtColor = RgbColor.Read(reader);
            RgbColor pantsColor = RgbColor.Read(reader);
            RgbColor shoeColor = RgbColor.Read(reader);
            appearance = new CompanionAppearance(
                name, skinVariant, hair,
                hairColor, eyeColor, skinColor,
                shirtColor, underShirtColor, pantsColor, shoeColor);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException)
        {
            error = "外观数据包不完整或已损坏。";
            return false;
        }
    }

    // Compatible with Terraria's native UICharacterCreation Copy/Paste character template JSON.
    public string ToVanillaTemplateJson()
    {
        var payload = new Dictionary<string, object>
        {
            ["version"] = 1,
            ["hairStyle"] = Hair,
            ["clothingStyle"] = SkinVariant,
            ["hairColor"] = HairColor.ToHex(),
            ["eyeColor"] = EyeColor.ToHex(),
            ["skinColor"] = SkinColor.ToHex(),
            ["shirtColor"] = ShirtColor.ToHex(),
            ["underShirtColor"] = UnderShirtColor.ToHex(),
            ["pantsColor"] = PantsColor.ToHex(),
            ["shoeColor"] = ShoeColor.ToHex()
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    public static bool TryApplyVanillaTemplateJson(string? json, CompanionAppearance current, int maxHairCount,
        out CompanionAppearance updated)
    {
        updated = current;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            var map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
                map[prop.Name] = prop.Value;

            if (!map.TryGetValue("version", out var ver) || ver.ValueKind != JsonValueKind.Number || ver.GetInt32() != 1)
                return false;

            int hair = current.Hair;
            int skinVariant = current.SkinVariant;
            RgbColor hairColor = current.HairColor;
            RgbColor eyeColor = current.EyeColor;
            RgbColor skinColor = current.SkinColor;
            RgbColor shirtColor = current.ShirtColor;
            RgbColor underShirtColor = current.UnderShirtColor;
            RgbColor pantsColor = current.PantsColor;
            RgbColor shoeColor = current.ShoeColor;
            bool changed = false;

            int limit = Math.Max(1, maxHairCount);
            if (map.TryGetValue("hairStyle", out var hs) && hs.ValueKind == JsonValueKind.Number &&
                hs.TryGetInt32(out int parsedHair) && parsedHair >= 0 && parsedHair < limit)
            {
                hair = parsedHair;
                changed = true;
            }
            if (map.TryGetValue("clothingStyle", out var cs) && cs.ValueKind == JsonValueKind.Number &&
                cs.TryGetInt32(out int parsedStyle) && IsValidSkinVariant(parsedStyle))
            {
                skinVariant = parsedStyle;
                changed = true;
            }
            static bool ReadColor(Dictionary<string, JsonElement> dict, string key, ref RgbColor target)
            {
                if (!dict.TryGetValue(key, out var elem) || elem.ValueKind != JsonValueKind.String) return false;
                if (!RgbColor.TryParseHex(elem.GetString(), out RgbColor parsed)) return false;
                target = parsed;
                return true;
            }
            changed |= ReadColor(map, "hairColor", ref hairColor);
            changed |= ReadColor(map, "eyeColor", ref eyeColor);
            changed |= ReadColor(map, "skinColor", ref skinColor);
            changed |= ReadColor(map, "shirtColor", ref shirtColor);
            changed |= ReadColor(map, "underShirtColor", ref underShirtColor);
            changed |= ReadColor(map, "pantsColor", ref pantsColor);
            changed |= ReadColor(map, "shoeColor", ref shoeColor);

            if (!changed) return false;
            updated = current with
            {
                Hair = hair,
                SkinVariant = skinVariant,
                HairColor = hairColor,
                EyeColor = eyeColor,
                SkinColor = skinColor,
                ShirtColor = shirtColor,
                UnderShirtColor = underShirtColor,
                PantsColor = pantsColor,
                ShoeColor = shoeColor
            };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
