using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace TerrariaPlayerAgent.Common;

// Thin Terraria/tModLoader adapter for CompanionAppearance.
// Handles Player read/write, isolated preview player creation, TagCompound persistence,
// native HSL conversion, creation-time hairstyle list (including ModHair), and
// vanilla-faithful character randomization without touching Main.gameMenu or .plr files.
internal static class CompanionAppearanceNative
{
    internal static int MaxHairCount => Math.Max(CompanionAppearance.VanillaHairCount, HairLoader.Count);

    internal static Color ToXna(RgbColor c) => new(c.R, c.G, c.B, 255);
    internal static RgbColor FromXna(Color c) => new(c.R, c.G, c.B);

    internal static CompanionAppearance CaptureFrom(Player player) => new(
        Name: string.IsNullOrWhiteSpace(player.name) ? CompanionAppearance.DefaultName : player.name,
        SkinVariant: player.skinVariant,
        Hair: player.hair,
        HairColor: FromXna(player.hairColor),
        EyeColor: FromXna(player.eyeColor),
        SkinColor: FromXna(player.skinColor),
        ShirtColor: FromXna(player.shirtColor),
        UnderShirtColor: FromXna(player.underShirtColor),
        PantsColor: FromXna(player.pantsColor),
        ShoeColor: FromXna(player.shoeColor));

    // Applies ONLY appearance fields + name. Never mutates inventory, armor, HP/MP, growth, buffs, or slot identity.
    internal static void ApplyTo(Player player, CompanionAppearance appearance)
    {
        CompanionAppearance safe = appearance.SanitizeForRestore(MaxHairCount);
        player.name = safe.Name;
        player.skinVariant = safe.SkinVariant;
        player.hair = safe.Hair;
        player.hairColor = ToXna(safe.HairColor);
        player.eyeColor = ToXna(safe.EyeColor);
        player.skinColor = ToXna(safe.SkinColor);
        player.shirtColor = ToXna(safe.ShirtColor);
        player.underShirtColor = ToXna(safe.UnderShirtColor);
        player.pantsColor = ToXna(safe.PantsColor);
        player.shoeColor = ToXna(safe.ShoeColor);
    }

    // Creates a completely isolated temporary Player for UI editing & UICharacter preview.
    // Never inserted into Main.player[] and never saved as a .plr file.
    internal static Player CreatePreviewPlayer(CompanionAppearance initial)
    {
        var preview = new Player
        {
            whoAmI = 255,
            active = true,
            dead = false,
            direction = 1,
            difficulty = PlayerDifficultyID.SoftCore
        };
        ApplyTo(preview, initial);
        return preview;
    }

    // Mirrors Terraria's UICharacterCreation.ScaledHslToRgb / RgbToScaledHsl (luminosity mapped to [0.15, 1.0]).
    internal static Color ScaledHslToRgb(Vector3 hsl) => ScaledHslToRgb(hsl.X, hsl.Y, hsl.Z);
    internal static Color ScaledHslToRgb(float hue, float saturation, float luminosity) =>
        Main.hslToRgb(hue, saturation, luminosity * 0.85f + 0.15f);

    internal static Vector3 RgbToScaledHsl(Color color)
    {
        Vector3 hsl = Main.rgbToHsl(color);
        hsl.Z = (hsl.Z - 0.15f) / 0.85f;
        return Vector3.Clamp(hsl, Vector3.Zero, Vector3.One);
    }

    internal static Vector3 RandomHslVector() =>
        new(Main.rand.NextFloat(), Main.rand.NextFloat(), Main.rand.NextFloat());

    // Builds the exact character-creation hairstyle list without mutating Main.gameMenu or Main.Hairstyles.
    internal static List<int> GetCreationHairstyles()
    {
        var helper = new HairstyleUnlocksHelper();
        helper.AvailableHairstyles.Clear();
        helper.AvailableHairstyles.AddRange(CompanionAppearance.VanillaCreationHairstyles);
        try
        {
            HairLoader.UpdateUnlocks(helper, inCharacterCreation: true);
        }
        catch
        {
            // Headless / offline test environments without initialized ModLoader keep vanilla creation styles.
        }
        int limit = MaxHairCount;
        var unique = new List<int>(helper.AvailableHairstyles.Count);
        var seen = new HashSet<int>();
        foreach (int id in helper.AvailableHairstyles)
        {
            if (id >= 0 && id < limit && seen.Add(id))
                unique.Add(id);
        }
        if (unique.Count == 0) unique.Add(0);
        return unique;
    }

    // Mirrors Terraria 1.4.4.9 UICharacterCreation.Click_RandomizePlayer on an isolated preview Player.
    internal static void RandomizeAppearance(Player target, IReadOnlyList<int>? availableHairstyles = null)
    {
        var rand = Main.rand ?? new Terraria.Utilities.UnifiedRandom();
        IReadOnlyList<int> hairs = availableHairstyles is { Count: > 0 } ? availableHairstyles : GetCreationHairstyles();
        target.hair = hairs[rand.Next(hairs.Count)];

        Color RandColor() => ScaledHslToRgb(new Vector3(rand.NextFloat(), rand.NextFloat(), rand.NextFloat()));

        target.eyeColor = RandColor();
        while (target.eyeColor.R + target.eyeColor.G + target.eyeColor.B > 300)
            target.eyeColor = RandColor();

        float skinScale = rand.Next(60, 120) * 0.01f;
        if (skinScale > 1f) skinScale = 1f;
        target.skinColor = new Color(
            (byte)(rand.Next(240, 255) * skinScale),
            (byte)(rand.Next(110, 140) * skinScale),
            (byte)(rand.Next(75, 110) * skinScale));

        target.hairColor = RandColor();
        target.shirtColor = RandColor();
        target.underShirtColor = RandColor();
        target.pantsColor = RandColor();
        target.shoeColor = RandColor();

        int[] styles = CompanionAppearance.ValidClothStyles;
        target.skinVariant = styles[rand.Next(styles.Length)];

        // Match vanilla hair-to-gender affinity, including ModHair.RandomizedCharacterCreationGender.
        if (target.hair < HairID.Count)
        {
            bool femaleHair = target.hair is 5 or 6 or 9 or 11 or 16 or 18 or 21 or 22 or 23 or 24 or 25 or 26
                or 29 or 31 or 32 or 34 or 35 or 36 or 41 or 44 or 46 or 47 or 50 or 136 or 138 or 140 or 141
                or 142 or 143 or 144 or 148 or 149 or 150 or 154 or 155 or 158 or 161;
            bool maleHair = target.hair is 1 or 2 or 3 or 4 or 7 or 8 or 10 or 12 or 13 or 14 or 15 or 17
                or 19 or 20 or 27 or 28 or 30 or 33 or 37 or 38 or 39 or 40 or 42 or 43 or 45 or 48 or 49
                or 137 or 139 or 147 or 151 or 157;
            if (femaleHair) target.Male = false;
            else if (maleHair) target.Male = true;
            else target.Male = rand.NextBool();
        }
        else
        {
            ModHair? modHair = HairLoader.GetHair(target.hair);
            if (modHair != null)
            {
                target.Male = modHair.RandomizedCharacterCreationGender switch
                {
                    Gender.Male => true,
                    Gender.Female => false,
                    _ => rand.NextBool()
                };
            }
            else target.Male = rand.NextBool();
        }
    }

    internal static TagCompound SaveTag(CompanionAppearance appearance)
    {
        CompanionAppearance safe = appearance.SanitizeForRestore(MaxHairCount);
        return new TagCompound
        {
            ["version"] = CompanionAppearance.ProfileVersion,
            ["name"] = safe.Name,
            ["skinVariant"] = safe.SkinVariant,
            ["hair"] = safe.Hair,
            ["hairColor"] = PackRgb(safe.HairColor),
            ["eyeColor"] = PackRgb(safe.EyeColor),
            ["skinColor"] = PackRgb(safe.SkinColor),
            ["shirtColor"] = PackRgb(safe.ShirtColor),
            ["underShirtColor"] = PackRgb(safe.UnderShirtColor),
            ["pantsColor"] = PackRgb(safe.PantsColor),
            ["shoeColor"] = PackRgb(safe.ShoeColor)
        };
    }

    internal static CompanionAppearance LoadTag(TagCompound? tag)
    {
        if (tag == null || tag.Count == 0) return CompanionAppearance.Default;
        CompanionAppearance fallback = CompanionAppearance.Default;
        string name = tag.ContainsKey("name") ? tag.GetString("name") : fallback.Name;
        int skinVariant = tag.ContainsKey("skinVariant") ? tag.GetInt("skinVariant") : fallback.SkinVariant;
        int hair = tag.ContainsKey("hair") ? tag.GetInt("hair") : fallback.Hair;
        RgbColor Read(string key, RgbColor def) => tag.ContainsKey(key) ? UnpackRgb(tag.GetInt(key)) : def;
        var loaded = new CompanionAppearance(
            name, skinVariant, hair,
            Read("hairColor", fallback.HairColor),
            Read("eyeColor", fallback.EyeColor),
            Read("skinColor", fallback.SkinColor),
            Read("shirtColor", fallback.ShirtColor),
            Read("underShirtColor", fallback.UnderShirtColor),
            Read("pantsColor", fallback.PantsColor),
            Read("shoeColor", fallback.ShoeColor));
        return loaded.SanitizeForRestore(MaxHairCount);
    }

    private static int PackRgb(RgbColor c) => (c.R << 16) | (c.G << 8) | c.B;
    private static RgbColor UnpackRgb(int packed) =>
        new((byte)((packed >> 16) & 0xFF), (byte)((packed >> 8) & 0xFF), (byte)(packed & 0xFF));
}
