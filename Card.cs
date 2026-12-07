using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;

namespace SystemPerformance;

internal static class Card
{
    public const int SamplesPerMinute = 60;
    private static readonly Color Blue = Color.FromArgb(54, 132, 220);
    private static readonly Color Teal = Color.FromArgb(0, 153, 126);
    private static readonly Color Violet = Color.FromArgb(156, 101, 224);
    private static readonly Color Orange = Color.FromArgb(218, 130, 37);

    private sealed record Tile(string Label, string Value, string Detail, string Image, string AltText);

    public static readonly string Template = Build(Enumerable.Range(0, 4).Select(i => new Tile(
        Binding(i, nameof(Tile.Label)), Binding(i, nameof(Tile.Value)), Binding(i, nameof(Tile.Detail)),
        Binding(i, nameof(Tile.Image)), Binding(i, nameof(Tile.AltText)))).ToArray());

    private static string Binding(int index, string property) => "$" + $"{{tiles[{index}].{property}}}";

    public static string Render(IReadOnlyList<Reading> history) => Build(Tiles(history));
    public static string Data(IReadOnlyList<Reading> history) => JsonSerializer.Serialize(new { tiles = Tiles(history) });

    private static Tile[] Tiles(IReadOnlyList<Reading> history)
    {
        var latest = history[^1];
        var down = history.Select(sample => sample.Download).ToArray();
        var up = history.Select(sample => sample.Upload).ToArray();
        double networkScale = Math.Max(1000, down.Concat(up).Max() ?? 0);
        var memoryDetail = latest.TotalMemoryGiB is double total && latest.Memory is double used
            ? $"{total * used / 100:0.0} / {total:0.0} GB" : "正在采样";
        bool connected = latest.Download.HasValue && latest.Upload.HasValue;

        return
        [
            new Tile("处理器", Percent(latest.Cpu),
                latest.Cpu is null ? "正在采样" : latest.CpuUsesUtility ? "按频率折算" : "忙碌时间占比",
                Chart(100, (history.Select(s => s.Cpu).ToArray(), Blue)), "处理器利用率曲线"),
            new Tile("内存", Percent(latest.Memory), memoryDetail,
                Chart(100, (history.Select(s => s.Memory).ToArray(), Teal)), "内存使用曲线"),
            new Tile("显卡", Percent(latest.Gpu), latest.Gpu.HasValue ? "最忙 GPU 引擎" : "暂时无读数",
                Chart(100, (history.Select(s => s.Gpu).ToArray(), Violet)), "显卡利用率曲线"),
            new Tile(latest.NetworkKind is { } kind ? $"网络 · {kind}" : "网络",
                connected ? $"↓ {Rate(latest.Download!.Value)}" : latest.NetworkStatus,
                connected ? $"↑ {Rate(latest.Upload!.Value)}" : "发送和接收速率",
                Chart(networkScale, (down, Blue), (up, Orange)), "蓝色为接收，橙色为发送")
        ];
    }

    private static string Build(Tile[] tiles) => JsonSerializer.Serialize(new
    {
        type = "AdaptiveCard",
        version = "1.5",
        lang = "zh-CN",
        body = new[]
        {
            Pair(Cell(tiles[0]), Cell(tiles[1])),
            Pair(Cell(tiles[2]), Cell(tiles[3])),
            Text("最近 60 秒  ·  ↓ 接收  ↑ 发送", subtle: true, spacing: "Small")
        }
    });

    private static object Text(string text, string size = "Small", string weight = "Default",
        bool subtle = false, string spacing = "None") =>
        new { type = "TextBlock", text, size, weight, isSubtle = subtle, spacing, wrap = false, maxLines = 1 };

    private static object Pair(object left, object right) =>
        new { type = "ColumnSet", spacing = "Medium", columns = new[] { left, right } };

    private static object Cell(Tile tile) => new
    {
        type = "Column", width = "stretch", items = new object[]
        {
            Text(tile.Label, subtle: true),
            Text(tile.Value, size: "Medium", weight: "Bolder", spacing: "Small"),
            Text(tile.Detail, subtle: true, spacing: "Small"),
            new { type = "Image", url = tile.Image, altText = tile.AltText, size = "Stretch", height = "34px", spacing = "Small" }
        }
    };

    private static string Percent(double? value) => value.HasValue ? $"{value:0}%" : "—";

    private static string Rate(double bps) => bps switch
    {
        >= 1e9 => $"{bps / 1e9:0.0} Gbps",
        >= 1e6 => $"{bps / 1e6:0.0} Mbps",
        >= 1e3 => $"{bps / 1e3:0.0} Kbps",
        _ => $"{bps:0} bps"
    };

    private static string Chart(double maximum, params (double?[] Values, Color Color)[] series)
    {
        const int width = 296, height = 68;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;

        using var grid = new Pen(Color.FromArgb(63, 123, 132, 146), 1);
        foreach (int y in new[] { 7, 33, 60 })
            graphics.DrawLine(grid, 4, y, width - 4, y);

        foreach (var (values, color) in series)
        {
            using var pen = new Pen(color, 3.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var dot = new SolidBrush(color);
            PointF? previous = null;
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] is not double value)
                {
                    previous = null;
                    continue;
                }
                float x = 5 + (width - 10) * (SamplesPerMinute - values.Length + i) / (float)(SamplesPerMinute - 1);
                float y = 59 - (float)Math.Clamp(value / maximum, 0, 1) * 51;
                var point = new PointF(x, y);
                if (previous is PointF from)
                    graphics.DrawLine(pen, from, point);
                else
                    graphics.FillEllipse(dot, x - 1.75f, y - 1.75f, 3.5f, 3.5f);
                previous = point;
            }
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(stream.ToArray());
    }

    public static Reading[] Example() => Enumerable.Range(0, SamplesPerMinute).Select(i => new Reading(
        27 + 14 * Math.Sin(i * 0.24) + 6 * Math.Cos(i * 0.71),
        true,
        57 + 2 * Math.Sin(i * 0.16) + i / 18d,
        33 + 24 * Math.Sin(i * 0.28) + 8 * Math.Cos(i * 0.56),
        1e6 * (4 + 3 * Math.Sin(i * 0.41)),
        1e6 * (1 + 0.6 * Math.Cos(i * 0.53)), 32, "已连接", "以太网")).ToArray();
}
