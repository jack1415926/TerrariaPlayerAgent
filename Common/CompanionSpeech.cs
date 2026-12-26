using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.UI;

namespace TerrariaPlayerAgent.Common;

public readonly record struct SpeechHistoryEntry(
    SpeechChannel Channel,
    string Text,
    string TimeLabel,
    long ReceivedAtMs);

// Client-side owner of AI speech history and overhead world-anchored speech bubbles.
// Never modifies vanilla chat internals or authoritative server state.
public sealed class CompanionSpeech : ModSystem
{
    public const int MaxHistory = 80;
    private const long BubbleFadeMs = 550;
    private const float BubbleMaxTextWidth = 236f;
    private const float BubbleTextScale = 0.78f;

    private readonly List<SpeechHistoryEntry> history = new();
    private string? bubbleText;
    private SpeechChannel bubbleChannel;
    private long bubbleUntilMs;
    private int historyVersion;
    private int unreadCount;

    internal IReadOnlyList<SpeechHistoryEntry> History => history;
    internal int HistoryVersion => historyVersion;
    internal int UnreadCount => unreadCount;

    internal void MarkRead() => unreadCount = 0;

    internal void ClearHistory()
    {
        history.Clear();
        unreadCount = 0;
        historyVersion++;
    }

    public override void OnWorldUnload()
    {
        history.Clear();
        bubbleText = null;
        bubbleUntilMs = 0;
        unreadCount = 0;
        historyVersion++;
    }

    internal void Receive(SpeechChannel channel, string text, bool mirrorToChat, bool showBubble)
    {
        if (Main.dedServ) return;
        text = text.Trim();
        if (text.Length == 0) return;

        long now = Environment.TickCount64;
        history.Add(new SpeechHistoryEntry(channel, text, DateTime.Now.ToString("HH:mm"), now));
        if (history.Count > MaxHistory) history.RemoveAt(0);
        historyVersion++;
        if (channel != SpeechChannel.Player) unreadCount++;

        if (showBubble)
        {
            bubbleText = text;
            bubbleChannel = channel;
            long durationMs = Math.Clamp(3400L + text.Length * 75L, 4000L, 6500L);
            bubbleUntilMs = now + durationMs;
        }

        if (mirrorToChat)
        {
            string speaker = ModContent.GetInstance<MultiplayerProbe>()?.ActorName is { Length: > 0 } actorName
                ? actorName : "队友";
            (string prefix, Color color) = channel switch
            {
                SpeechChannel.Alert => ($"[{speaker} 预警] ", new Color(246, 178, 92)),
                SpeechChannel.Companion => ($"[{speaker}] ", new Color(164, 219, 255)),
                SpeechChannel.Player => ("[你] ", new Color(138, 224, 168)),
                _ => ($"[{speaker}] ", new Color(214, 224, 238))
            };
            Main.NewText(prefix + text, color);
        }
    }

    internal static string StripTpaPrefix(string reply)
    {
        string text = reply.Trim();
        if (text.StartsWith("[TPA] ", StringComparison.Ordinal))
            return text[6..].Trim();
        if (text.StartsWith("[TPA ", StringComparison.Ordinal))
        {
            int close = text.IndexOf(']');
            if (close is > 5 and <= 16)
                return text[(close + 1)..].Trim();
        }
        return text;
    }

    internal void ReceiveReply(string reply)
    {
        string text = StripTpaPrefix(reply);
        if (text.Length == 0) return;
        if (history.Count > 0 && history[^1] is { Channel: SpeechChannel.Companion } last &&
            last.Text == text && Environment.TickCount64 - last.ReceivedAtMs < 250) return;
        Receive(SpeechChannel.Companion, text, false, false);
    }

    public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
    {
        if (Main.dedServ) return;
        int index = layers.FindIndex(layer => layer.Name == "Vanilla: Entity Health Bars");
        if (index < 0) index = layers.FindIndex(layer => layer.Name == "Vanilla: Mouse Text");
        if (index < 0) return;

        layers.Insert(index, new LegacyGameInterfaceLayer(
            "TerrariaPlayerAgent: 队友气泡",
            DrawBubbleLayer,
            InterfaceScaleType.UI));
    }

    private bool DrawBubbleLayer()
    {
        if (Main.netMode != NetmodeID.MultiplayerClient || Main.gameMenu || string.IsNullOrEmpty(bubbleText))
            return true;

        long remaining = bubbleUntilMs - Environment.TickCount64;
        if (remaining <= 0)
        {
            bubbleText = null;
            return true;
        }

        var probe = ModContent.GetInstance<MultiplayerProbe>();
        if (probe.MirrorTopWorld is not Vector2 worldTop) return true;

        Vector2 screen = Vector2.Transform(worldTop - Main.screenPosition, Main.GameViewMatrix.TransformationMatrix) / Main.UIScale;
        // Skip drawing if the AI mirror is off-screen; alerts already mirror to chat and everything is in history.
        if (screen.X < -40 || screen.X > Main.screenWidth + 40 || screen.Y < -20 || screen.Y > Main.screenHeight + 40)
            return true;

        float alpha = remaining < BubbleFadeMs ? Math.Clamp(remaining / (float)BubbleFadeMs, 0f, 1f) : 1f;
        DynamicSpriteFont font = FontAssets.MouseText.Value;
        List<string> lines = WrapText(font, bubbleText, BubbleMaxTextWidth, BubbleTextScale);
        if (lines.Count == 0) return true;

        float lineHeight = font.LineSpacing * BubbleTextScale * 0.92f;
        float contentWidth = 0f;
        foreach (string line in lines)
            contentWidth = Math.Max(contentWidth, font.MeasureString(line).X * BubbleTextScale);

        const float padX = 10f, padY = 6f;
        int boxW = (int)Math.Ceiling(contentWidth + padX * 2f);
        int boxH = (int)Math.Ceiling(lines.Count * lineHeight + padY * 2f);
        int rawY = (int)Math.Round(screen.Y - boxH - 18f);
        int x = Math.Clamp((int)Math.Round(screen.X - boxW * 0.5f), 8, Math.Max(8, Main.screenWidth - boxW - 8));
        int y = Math.Clamp(rawY, 8, Math.Max(8, Main.screenHeight - boxH - 16));
        bool drawTail = rawY >= 8;

        (Color fill, Color border, Color textColor) = bubbleChannel switch
        {
            SpeechChannel.Alert => (new Color(44, 24, 24, 232), new Color(230, 148, 76), new Color(255, 234, 206)),
            SpeechChannel.Companion => (new Color(22, 32, 48, 235), new Color(214, 180, 108), new Color(242, 246, 252)),
            SpeechChannel.Player => (new Color(20, 38, 30, 232), new Color(110, 198, 142), new Color(224, 246, 232)),
            _ => (new Color(20, 27, 40, 226), new Color(118, 148, 186), new Color(230, 238, 248))
        };

        Texture2D pixel = TextureAssets.MagicPixel.Value;
        SpriteBatch sb = Main.spriteBatch;
        var rect = new Rectangle(x, y, boxW, boxH);

        // Soft drop shadow + crisp 1px framed bubble + stepped pointer triangle
        sb.Draw(pixel, new Rectangle(x + 2, y + 2, boxW, boxH), new Color(0, 0, 0, 110) * alpha);
        sb.Draw(pixel, rect, fill * alpha);
        DrawBorder(sb, pixel, rect, border * alpha);

        if (drawTail)
        {
            int tailX = Math.Clamp((int)Math.Round(screen.X), x + 10, x + boxW - 10);
            sb.Draw(pixel, new Rectangle(tailX - 4, y + boxH, 9, 2), fill * alpha);
            sb.Draw(pixel, new Rectangle(tailX - 2, y + boxH + 2, 5, 2), fill * alpha);
            sb.Draw(pixel, new Rectangle(tailX - 5, y + boxH, 1, 2), border * alpha);
            sb.Draw(pixel, new Rectangle(tailX + 5, y + boxH, 1, 2), border * alpha);
            sb.Draw(pixel, new Rectangle(tailX - 3, y + boxH + 2, 1, 2), border * alpha);
            sb.Draw(pixel, new Rectangle(tailX + 3, y + boxH + 2, 1, 2), border * alpha);
            sb.Draw(pixel, new Rectangle(tailX - 2, y + boxH + 4, 5, 1), border * alpha);
        }

        float textY = y + padY;
        foreach (string line in lines)
        {
            Vector2 pos = new(x + padX, textY);
            Utils.DrawBorderStringFourWay(sb, font, line, pos.X, pos.Y,
                textColor * alpha, new Color(10, 14, 22) * (alpha * 0.85f), Vector2.Zero, BubbleTextScale);
            textY += lineHeight;
        }
        return true;
    }

    internal static void DrawBorder(SpriteBatch sb, Texture2D pixel, Rectangle rect, Color color)
    {
        sb.Draw(pixel, new Rectangle(rect.X, rect.Y, rect.Width, 1), color);
        sb.Draw(pixel, new Rectangle(rect.X, rect.Bottom - 1, rect.Width, 1), color);
        sb.Draw(pixel, new Rectangle(rect.X, rect.Y, 1, rect.Height), color);
        sb.Draw(pixel, new Rectangle(rect.Right - 1, rect.Y, 1, rect.Height), color);
    }

    internal static List<string> WrapText(DynamicSpriteFont font, string text, float maxWidth, float scale, int maxLines = 4)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(text)) return result;

        string[] paragraphs = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        bool truncated = false;
        for (int p = 0; p < paragraphs.Length && !truncated; p++)
        {
            string para = paragraphs[p];
            if (para.Length == 0) continue;

            int start = 0;
            while (start < para.Length)
            {
                int end = start;
                while (end < para.Length)
                {
                    int next = end + (char.IsHighSurrogate(para[end]) && end + 1 < para.Length ? 2 : 1);
                    string slice = para.Substring(start, next - start);
                    if (font.MeasureString(slice).X * scale > maxWidth && end > start)
                        break;
                    end = next;
                }
                if (end == start)
                    end += char.IsHighSurrogate(para[start]) && start + 1 < para.Length ? 2 : 1;

                result.Add(para.Substring(start, end - start));
                start = end;

                bool hasMore = start < para.Length || p + 1 < paragraphs.Length;
                if (maxLines > 0 && result.Count >= maxLines && hasMore)
                {
                    string last = result[^1];
                    while (last.Length > 0 && font.MeasureString(last + "…").X * scale > maxWidth)
                    {
                        int drop = last.Length >= 2 && char.IsLowSurrogate(last[^1]) ? 2 : 1;
                        last = last[..^drop];
                    }
                    result[^1] = last + "…";
                    truncated = true;
                    break;
                }
            }
        }
        return result;
    }
}
