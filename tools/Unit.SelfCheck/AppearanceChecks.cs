using System;
using System.IO;
using System.Linq;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.UnitSelfCheck;

// Offline checks for 15.1P CompanionAppearance model, wire protocol, template JSON,
// validation boundaries, and post-rename @mention routing.
internal static class AppearanceChecks
{
    public static void Run(CheckRunner r)
    {
        DefaultMatchesLegacyAppearance(r);
        NameValidationAndSanitization(r);
        VariantAndHairBounds(r);
        WireRoundtripAndProtocolErrors(r);
        VanillaTemplateJsonRoundtrip(r);
        RgbHexParsing(r);
        RenameMentionRouting(r);
    }

    private static void DefaultMatchesLegacyAppearance(CheckRunner r)
    {
        CompanionAppearance def = CompanionAppearance.Default;
        r.Check("default name is Agent Demo", def.Name == "Agent Demo");
        r.Check("default skinVariant is MaleStarter (0)", def.SkinVariant == 0 && def.IsMale);
        r.Check("default hair is 0", def.Hair == 0);
        r.Check("default shirt matches legacy DemoPlayerSystem", def.ShirtColor == new RgbColor(60, 150, 230));
        r.Check("default undershirt matches legacy DemoPlayerSystem", def.UnderShirtColor == new RgbColor(220, 230, 240));
        r.Check("default pants match legacy DemoPlayerSystem", def.PantsColor == new RgbColor(45, 55, 85));
        r.Check("default shoes match legacy DemoPlayerSystem", def.ShoeColor == new RgbColor(70, 65, 55));
        r.Check("default hair/eye/skin match vanilla Player defaults",
            def.HairColor == new RgbColor(215, 90, 55) &&
            def.EyeColor == new RgbColor(105, 90, 75) &&
            def.SkinColor == new RgbColor(255, 125, 90));
        r.Check("default passes validation", def.TryValidate(CompanionAppearance.VanillaHairCount, out _, out string? err) && err == null);
    }

    private static void NameValidationAndSanitization(CheckRunner r)
    {
        r.Check("rejects empty name", !CompanionAppearance.TryValidateName("   ", out _, out _));
        r.Check("rejects slash prefix", !CompanionAppearance.TryValidateName("/tpamp", out _, out _));
        r.Check("rejects mention prefix", !CompanionAppearance.TryValidateName("@星尘", out _, out _));
        r.Check("strips control chars and trims", CompanionAppearance.TryValidateName("  星\r\n尘\t ", out string clean, out _) && clean == "星尘");
        r.Check("truncates raw input at 20 chars", CompanionAppearance.SanitizeNameInput(new string('A', 30)).Length == 20);
        r.Check("accepts 20-char name", CompanionAppearance.TryValidateName(new string('星', 20), out string exact, out _) && exact.Length == 20);
        r.Check("accepts name with spaces", CompanionAppearance.TryValidateName("Star Knight", out string spaced, out _) && spaced == "Star Knight");
    }

    private static void VariantAndHairBounds(CheckRunner r)
    {
        r.Check("exactly 10 valid cloth styles (5 male + 5 female)",
            CompanionAppearance.ValidClothStyles.Length == 10 &&
            CompanionAppearance.MaleClothStyles.Length == 5 &&
            CompanionAppearance.FemaleClothStyles.Length == 5);
        r.Check("DisplayDoll variants 10 and 11 are rejected",
            !CompanionAppearance.IsValidSkinVariant(10) && !CompanionAppearance.IsValidSkinVariant(11));
        r.Check("negative variant rejected", !CompanionAppearance.IsValidSkinVariant(-1));
        r.Check("creation hairstyles list has 70 unique vanilla styles",
            CompanionAppearance.VanillaCreationHairstyles.Length == 70 &&
            CompanionAppearance.VanillaCreationHairstyles.Distinct().Count() == 70);

        var badStyle = CompanionAppearance.Default with { SkinVariant = 10 };
        r.Check("validation rejects DisplayDoll skinVariant", !badStyle.TryValidate(165, out _, out _));
        var badHair = CompanionAppearance.Default with { Hair = 165 };
        r.Check("validation rejects out-of-range hair", !badHair.TryValidate(165, out _, out _));
        r.Check("validation accepts modded hair when maxHairCount allows it", badHair.TryValidate(180, out _, out _));

        // Restore sanitization gracefully falls back on unloaded modded hair / corrupted fields.
        var corrupted = new CompanionAppearance("   ", 11, 999,
            new RgbColor(1, 2, 3), new RgbColor(4, 5, 6), new RgbColor(7, 8, 9),
            new RgbColor(10, 11, 12), new RgbColor(13, 14, 15), new RgbColor(16, 17, 18), new RgbColor(19, 20, 21));
        CompanionAppearance sanitized = corrupted.SanitizeForRestore(165);
        r.Check("restore fallback fixes invalid name/variant/hair while keeping colors",
            sanitized.Name == CompanionAppearance.DefaultName &&
            sanitized.SkinVariant == 0 &&
            sanitized.Hair == 0 &&
            sanitized.HairColor == new RgbColor(1, 2, 3));
    }

    private static void WireRoundtripAndProtocolErrors(CheckRunner r)
    {
        var custom = new CompanionAppearance(
            Name: "星尘旅者",
            SkinVariant: 7,
            Hair: 42,
            HairColor: new RgbColor(235, 190, 80),
            EyeColor: new RgbColor(40, 120, 210),
            SkinColor: new RgbColor(245, 180, 140),
            ShirtColor: new RgbColor(90, 160, 120),
            UnderShirtColor: new RgbColor(240, 240, 250),
            PantsColor: new RgbColor(60, 70, 95),
            ShoeColor: new RgbColor(110, 80, 55));

        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
            custom.Write(w);
        ms.Position = 0;
        using (var rd = new BinaryReader(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            r.Check("wire read succeeds", CompanionAppearance.TryRead(rd, out CompanionAppearance decoded, out string? err) && err == null);
            r.Check("wire roundtrip preserves every field", decoded == custom);
        }

        // Unsupported wire version must be rejected cleanly.
        using var badVer = new MemoryStream(new byte[] { 99, 0, 0 });
        using (var rd = new BinaryReader(badVer))
            r.Check("unsupported wire version rejected", !CompanionAppearance.TryRead(rd, out _, out string? verErr) && verErr != null);

        // Truncated packet must fail safely without throwing.
        using var truncated = new MemoryStream(new byte[] { CompanionAppearance.WireVersion, 3, (byte)'a' });
        using (var rd = new BinaryReader(truncated))
            r.Check("truncated wire payload rejected cleanly", !CompanionAppearance.TryRead(rd, out _, out string? truncErr) && truncErr != null);
    }

    private static void VanillaTemplateJsonRoundtrip(CheckRunner r)
    {
        var custom = new CompanionAppearance(
            Name: "保持原名",
            SkinVariant: 9,
            Hair: 23,
            HairColor: new RgbColor(180, 75, 220),
            EyeColor: new RgbColor(30, 90, 150),
            SkinColor: new RgbColor(230, 165, 130),
            ShirtColor: new RgbColor(50, 120, 200),
            UnderShirtColor: new RgbColor(210, 220, 230),
            PantsColor: new RgbColor(40, 50, 70),
            ShoeColor: new RgbColor(90, 60, 40));

        string json = custom.ToVanillaTemplateJson();
        r.Check("template json matches Terraria keys", json.Contains("\"hairStyle\"") && json.Contains("\"clothingStyle\"") && json.Contains("\"hairColor\""));
        r.Check("template paste updates appearance while preserving target name",
            CompanionAppearance.TryApplyVanillaTemplateJson(json, CompanionAppearance.Default with { Name = "保留名字" }, 165, out CompanionAppearance pasted) &&
            pasted.Name == "保留名字" &&
            pasted.SkinVariant == 9 &&
            pasted.Hair == 23 &&
            pasted.HairColor == custom.HairColor &&
            pasted.ShoeColor == custom.ShoeColor);

        r.Check("malformed template json rejected",
            !CompanionAppearance.TryApplyVanillaTemplateJson("{not json", CompanionAppearance.Default, 165, out _));
        r.Check("wrong version template json rejected",
            !CompanionAppearance.TryApplyVanillaTemplateJson("{\"version\":2,\"hairStyle\":5}", CompanionAppearance.Default, 165, out _));
    }

    private static void RgbHexParsing(CheckRunner r)
    {
        r.Check("parses #RRGGBB", RgbColor.TryParseHex("#3C96E6", out RgbColor c1) && c1 == new RgbColor(60, 150, 230));
        r.Check("parses RRGGBB without #", RgbColor.TryParseHex("ff8000", out RgbColor c2) && c2 == new RgbColor(255, 128, 0));
        r.Check("formats uppercase hex", c1.ToHex() == "#3C96E6");
        r.Check("rejects invalid hex", !RgbColor.TryParseHex("#ZZZZZZ", out _) && !RgbColor.TryParseHex("#123", out _));
    }

    private static void RenameMentionRouting(CheckRunner r)
    {
        foreach (var (text, expected, token) in new[]
        {
            ("确认执行。", CompanionInput.Control.Confirm, true),
            ("好，就这么做", CompanionInput.Control.Confirm, true),
            ("不确认", CompanionInput.Control.RejectOffer, true),
            ("算了吧", CompanionInput.Control.Dismiss, true),
            ("取消任务", CompanionInput.Control.Stop, false),
            ("算了，先别挖了。", CompanionInput.Control.Stop, false),
            ("确认？", CompanionInput.Control.None, false),
            ("算了，回来吧", CompanionInput.Control.None, false),
            ("好的", CompanionInput.Control.None, false)
        })
            r.Check("companion control and packet token agree: " + text,
                CompanionInput.ParseControl(text, out _) == expected && CompanionInput.ReferencesOffer(text) == token);
        r.Check("private and mention aliases reuse one item and equipment grammar",
            CompanionInput.TryAddress("@星尘：请把抓钩装上", false, "星尘", out string equip) &&
            CompanionInput.NormalizeSurvival(equip) == "装备抓钩" &&
            CompanionInput.TryAddress("用一颗生命水晶", true, "星尘", out string use) &&
            CompanionInput.NormalizeSurvival(use) == "使用生命水晶" &&
            CompanionInput.NormalizeSurvival("下坐骑") == "解除坐骑" &&
            CompanionInput.NormalizeSurvival("把坐骑收起来") == "解除坐骑");
        foreach (string line in new[] { "我刚下坐骑", "别把抓钩装上", "「用生命水晶」", "用生命水晶？", "用2颗生命水晶" })
            r.Check($"does not convert unrelated or unsafe expression {line}", CompanionInput.NormalizeSurvival(line) == line);
        r.Check("@renamed Chinese name with space",
            CompanionInput.TryAddress("@星尘 跟我来", false, "星尘", out string t1) && t1 == "跟我来");
        r.Check("@renamed Chinese name with full-width colon",
            CompanionInput.TryAddress("@星尘：帮我砍10个木材", false, "星尘", out string t2) && t2 == "帮我砍10个木材");
        r.Check("courtesy and replacement apply only to whole movement commands",
            CompanionInput.NormalizeMovement("麻烦你先跟我一起走吧") == "跟随我" &&
            CompanionInput.NormalizeMovement("算了，先过来帮我") == "回来" &&
            CompanionInput.NormalizeMovement("还是在这等我吧") == "原地等候" &&
            CompanionInput.NormalizeMovement("别跟着我走") == "别跟着我走" &&
            CompanionInput.NormalizeMovement("请跟我走，然后拆掉宝箱") == "请跟我走，然后拆掉宝箱");
        r.Check("@renamed English name with space (case-insensitive)",
            CompanionInput.TryAddress("@star knight 回来", false, "Star Knight", out string t3) && t3 == "回来");
        r.Check("@队友 generic mention still works after rename",
            CompanionInput.TryAddress("@队友 原地等候", false, "星尘", out string t4) && t4 == "原地等候");
        r.Check("@Agent Demo legacy mention still works after rename",
            CompanionInput.TryAddress("@Agent Demo 查看背包", false, "星尘", out string t5) && t5 == "查看背包");
        r.Check("private mode routes plain message after rename",
            CompanionInput.TryAddress("跟我来", true, "星尘", out string t6) && t6 == "跟我来");
        r.Check("@other player still ignored even in private mode",
            !CompanionInput.TryAddress("@其他玩家 跟我来", true, "星尘", out _));
        r.Check("slash command still ignored even in private mode",
            !CompanionInput.TryAddress("/tpamp status", true, "星尘", out _));
    }
}
