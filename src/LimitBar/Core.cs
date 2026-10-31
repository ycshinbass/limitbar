// 서버 응답 검증과 아이콘 렌더링.
// 사용량은 서버의 usedPercent에서 계산합니다. 누락된 한도는 100%로 추정하지 않습니다.
// 숫자와 막대는 논리 32픽셀 캔버스에서 그리고 실제 DPI 크기로 변환합니다.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace LimitBar
{
    internal static class Json
    {
        internal static Dictionary<string, object> Object(string value) { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(value); }
        internal static string Write(object value) { return new JavaScriptSerializer().Serialize(value); }
        internal static object Get(IDictionary<string, object> obj, string name) { object v; return obj != null && obj.TryGetValue(name, out v) ? v : null; }
        internal static Dictionary<string, object> Map(object value) { return value as Dictionary<string, object>; }
        internal static Dictionary<string, object> Child(IDictionary<string, object> obj, string name) { return Map(Get(obj, name)); }
        internal static string Text(IDictionary<string, object> obj, string name) { return Get(obj, name) as string; }
    }

    internal sealed class Quota
    {
        public double Remaining { get; set; }
        public long? ResetsAt { get; set; }
    }
    internal sealed class Snapshot
    {
        public Quota FiveHour { get; set; }
        public Quota Weekly { get; set; }
        public long FetchedAt { get; set; }
        internal static long Now { get { return DateTimeOffset.UtcNow.ToUnixTimeSeconds(); } }
        internal bool IsStale
        {
            get
            {
                if (Now - FetchedAt > Program.StaleAfterSeconds || FetchedAt > Now + 60) return true;
                foreach (var q in new[] { FiveHour, Weekly })
                    if (q != null && q.ResetsAt.HasValue && q.ResetsAt.Value <= Now) return true;
                return false;
            }
        }
        // primary/secondary의 순서를 가정하지 않고 기간 300분/10080분으로 한도를 식별합니다.
        internal static Snapshot Parse(Dictionary<string, object> result)
        {
            var bucket = Json.Child(Json.Child(result, "rateLimitsByLimitId"), "codex");
            if (bucket == null)
            {
                bucket = Json.Child(result, "rateLimits");
                string id = Json.Text(bucket, "limitId");
                if (id != null && id != "codex") bucket = null;
            }
            if (bucket == null) throw new InvalidDataException("Codex quota bucket is missing.");
            var value = new Snapshot { FetchedAt = Now };
            foreach (var key in new[] { "primary", "secondary" })
            {
                var window = Json.Child(bucket, key);
                if (window == null) continue;
                object durationValue = Json.Get(window, "windowDurationMins");
                if (durationValue == null) continue;
                double duration = Number(durationValue);
                if (duration != 300 && duration != 10080) continue;
                double used = Number(Json.Get(window, "usedPercent"));
                if (used < 0 || used > 100) throw new InvalidDataException("Invalid quota percentage.");
                var q = new Quota { Remaining = 100 - used };
                object reset = Json.Get(window, "resetsAt");
                if (reset != null)
                {
                    double timestamp = Number(reset);
                    if (timestamp <= 0 || timestamp > 253402300799 || timestamp != Math.Truncate(timestamp)) throw new InvalidDataException("Invalid reset timestamp.");
                    q.ResetsAt = (long)timestamp;
                }
                if (duration == 300) value.FiveHour = q; else value.Weekly = q;
            }
            if (value.FiveHour == null && value.Weekly == null) throw new InvalidDataException("Expected quota windows were not returned.");
            return value;
        }
        // 문자열/불리언을 숫자로 자동 변환하면 잘못된 응답을 정상 값으로 오인하므로 거절합니다.
        private static double Number(object value)
        {
            if (value == null || value is bool || value is string) throw new InvalidDataException("Invalid numeric field.");
            double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (Double.IsNaN(number) || Double.IsInfinity(number)) throw new InvalidDataException("Invalid numeric field.");
            return number;
        }
    }

    internal sealed class DisplayMetrics
    {
        public int Dpi { get; set; }
        public int Pixels { get; set; }
        public bool Small { get; set; }
        public int TaskbarPixels { get; set; }
        internal static bool SmallLayout(int height, int dpi) { return height > 0 && dpi > 0 && height * 96.0 / dpi < 40; }
    }

    internal static class IconRenderer
    {
        internal static string Percent(Quota q) { return q == null ? "확인 불가" : q.Remaining.ToString("0.#", CultureInfo.InvariantCulture) + "%"; }
        internal static Color ColorFor(Quota q, bool stale)
        {
            if (q == null || stale) return Color.FromArgb(145, 155, 168);
            if (q.Remaining <= 20) return Color.FromArgb(255, 100, 100);
            if (q.Remaining <= 50) return Color.FromArgb(255, 191, 70);
            return Color.FromArgb(68, 220, 164);
        }
        internal static Bitmap Draw(Snapshot usage, bool stale, bool numbers, bool small, int pixels)
        {
            var bitmap = new Bitmap(pixels, pixels, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.ScaleTransform(pixels / 32f, pixels / 32f);
                var values = new[] { usage == null ? null : usage.FiveHour, usage == null ? null : usage.Weekly };
                if (numbers) DrawNumber(g, values[0], stale, small);
                for (int i = 0; i < 2; i++)
                {
                    int y = !numbers ? new[] { 2, 19 }[i] : small ? new[] { 20, 27 }[i] : new[] { 23, 28 }[i];
                    int height = !numbers ? 11 : small ? 5 : 4;
                    using (var track = new SolidBrush(Color.FromArgb(75, 84, 98)))
                    {
                        g.FillRectangle(track, 0, y, 29, height);
                        g.FillRectangle(track, 29, y + 1, 3, height - 2);
                    }
                    using (var fill = new SolidBrush(ColorFor(values[i], stale)))
                        if (values[i] == null) g.FillRectangle(fill, 8, y + 2, 12, 1);
                        else g.FillRectangle(fill, 1, y + 1, (float)(27 * values[i].Remaining / 100), height - 2);
                }
                if (stale) using (var warning = new SolidBrush(Color.FromArgb(255, 191, 70))) g.FillRectangle(warning, 27, 15, 4, 4);
            }
            return bitmap;
        }
        // %를 뺀 공간까지 숫자에 사용합니다. 글꼴 비율과 두 막대의 기존 위치는 보존합니다.
        private static void DrawNumber(Graphics g, Quota quota, bool stale, bool small)
        {
            string text = quota == null ? "--" : quota.Remaining.ToString("0", CultureInfo.InvariantCulture);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = new GraphicsPath())
            using (var family = new FontFamily("Arial"))
            using (var matrix = new Matrix())
            using (var outline = new Pen(Color.FromArgb(230, 20, 24, 30), 1.5f))
            using (var fill = new SolidBrush(ColorFor(quota, stale)))
            {
                path.AddString(text, family, (int)FontStyle.Bold, 24, PointF.Empty, StringFormat.GenericTypographic);
                var bounds = path.GetBounds();
                float maxWidth = 31, maxHeight = small ? 18.5f : 22, areaHeight = small ? 19.5f : 23;
                float scale = Math.Min(maxWidth / bounds.Width, maxHeight / bounds.Height);
                matrix.Translate(-bounds.X, -bounds.Y); path.Transform(matrix);
                matrix.Reset(); matrix.Scale(scale, scale); path.Transform(matrix);
                matrix.Reset(); matrix.Translate((32 - bounds.Width * scale) / 2, (areaHeight - bounds.Height * scale) / 2); path.Transform(matrix);
                g.DrawPath(outline, path); g.FillPath(fill, path);
            }
            g.SmoothingMode = SmoothingMode.None;
        }
        // PNG를 ICO 스트림에 넣어 Icon이 자신의 핸들을 소유하게 합니다. 임시 Bitmap/Stream은 즉시 해제합니다.
        internal static Icon AsIcon(Bitmap bitmap)
        {
            using (bitmap)
            using (var png = new MemoryStream())
            using (var ico = new MemoryStream())
            using (var writer = new BinaryWriter(ico))
            {
                bitmap.Save(png, ImageFormat.Png); byte[] bytes = png.ToArray();
                writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)1);
                writer.Write((byte)bitmap.Width); writer.Write((byte)bitmap.Height); writer.Write((byte)0); writer.Write((byte)0);
                writer.Write((ushort)1); writer.Write((ushort)32); writer.Write((uint)bytes.Length); writer.Write((uint)22); writer.Write(bytes);
                writer.Flush(); ico.Position = 0;
                using (var icon = new Icon(ico, new Size(bitmap.Width, bitmap.Height))) return (Icon)icon.Clone();
            }
        }
        // 호스트 부분의 완전 일치로 악성 접미사/사용자 정보가 섞인 로그인 주소를 막습니다.
        internal static bool OfficialLoginUrl(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == "https" && uri.Port == 443 && String.IsNullOrEmpty(uri.UserInfo) &&
                (uri.Host == "chatgpt.com" || uri.Host == "auth.openai.com" || uri.Host == "auth0.openai.com");
        }
    }
}
