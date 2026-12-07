using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.Widgets;
using Microsoft.Windows.Widgets.Providers;
using WidgetHelper;

namespace SystemPerformance;

internal static class Program
{
    [MTAThread]
    private static void Main(string[] args)
    {
        if (args is ["--diagnose", var file])
        {
            using var sampler = new Sampler();
            var samples = new List<Reading>();
            using var timer = new PeriodicTimer(Sampler.Interval);
            var ticks = new List<long>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 6; i++)
            {
                ticks.Add(clock.ElapsedMilliseconds);
                samples.Add(sampler.Read());
                if (i < 5)
                    timer.WaitForNextTickAsync().AsTask().GetAwaiter().GetResult();
            }
            File.WriteAllText(file, JsonSerializer.Serialize(samples));
            File.WriteAllText(Path.ChangeExtension(file, ".card.json"), Card.Render(samples));
            File.WriteAllText(Path.ChangeExtension(file, ".data.json"), Card.Data(samples));
            File.WriteAllText(Path.ChangeExtension(file, ".template.json"), Card.Template);
            File.WriteAllText(Path.ChangeExtension(file, ".ticks.json"), JsonSerializer.Serialize(ticks));
            return;
        }
        if (args is ["--example", var exampleFile])
        {
            File.WriteAllText(exampleFile, Card.Render(Card.Example()));
            return;
        }
        if (args.Length == 0)
        {
            // Launching from Start opens the Windows host where this card is pinned.
            Process.Start(new ProcessStartInfo("ms-widgetboard:") { UseShellExecute = true })?.Dispose();
            return;
        }
        // Packaged COM appends -Embedding after the manifest's arguments.
        if (args[0] != "-RegisterProcessAsComServer")
            return;

        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            using var registration = RegistrationManager<PerformanceProvider>.RegisterProvider();
            WidgetRuntime.Run();
        }
        catch (Exception exception)
        {
            WidgetRuntime.ReportError(exception);
            throw;
        }
    }
}

[Guid("E0A58955-8BB6-450D-BDF9-09F3A74C46D8")]
public sealed class PerformanceProvider : IWidgetProvider
{
    public void CreateWidget(WidgetContext context) => WidgetRuntime.Show(context.Id, context.Size);
    public void Activate(WidgetContext context) => WidgetRuntime.Show(context.Id, context.Size);
    public void Deactivate(string widgetId) => WidgetRuntime.Hide(widgetId);
    public void DeleteWidget(string widgetId, string customState) => WidgetRuntime.Hide(widgetId);
    public void OnWidgetContextChanged(WidgetContextChangedArgs args)
    {
        var context = args.WidgetContext;
        WidgetRuntime.Resize(context.Id, context.Size);
    }
    public void OnActionInvoked(WidgetActionInvokedArgs args) { }
}

internal static class WidgetRuntime
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, WidgetSize> Visible = [];
    private static readonly HashSet<string> TemplateSent = [];
    private static readonly Queue<Reading> History = new(Card.SamplesPerMinute);
    private static WidgetSize? lastRecordedSize;

    public static void Run()
    {
        using var sampler = new Sampler();
        using var timer = new PeriodicTimer(Sampler.Interval);
        do
        {
            Reading sample = sampler.Read();
            lock (Gate)
            {
                if (History.Count == Card.SamplesPerMinute)
                    History.Dequeue();
                History.Enqueue(sample);
                if (Visible.Count > 0)
                {
                    string data = Card.Data(History.ToArray());
                    foreach (var (id, size) in Visible)
                        Update(id, size, data);
                }
            }
        } while (timer.WaitForNextTickAsync().AsTask().GetAwaiter().GetResult());
    }

    public static void Show(string id, WidgetSize size)
    {
        lock (Gate)
        {
            Visible[id] = size;
            TemplateSent.Remove(id);
            if (History.Count > 0)
                Update(id, size, Card.Data(History.ToArray()));
        }
    }

    public static void Hide(string id)
    {
        lock (Gate)
        {
            Visible.Remove(id);
            TemplateSent.Remove(id);
        }
    }

    public static void Resize(string id, WidgetSize size)
    {
        lock (Gate)
        {
            if (!Visible.ContainsKey(id))
                return;
            Visible[id] = size;
            if (History.Count > 0)
                Update(id, size, Card.Data(History.ToArray()));
        }
    }

    private static void Update(string id, WidgetSize size, string data)
    {
        try
        {
            var options = new WidgetUpdateRequestOptions(id) { Data = data };
            bool dataOnly = TemplateSent.Contains(id);
            if (!dataOnly)
                options.Template = Card.Template;
            WidgetManager.GetDefault().UpdateWidget(options);
            TemplateSent.Add(id);
            if (dataOnly && lastRecordedSize != size)
            {
                lastRecordedSize = size;
                WriteStatus($"持续数据更新已提交给 Windows 小组件面板。尺寸 {size}");
            }
        }
        catch (Exception exception)
        {
            TemplateSent.Remove(id);
            ReportError(exception);
        }
    }

    public static void ReportError(Exception exception) =>
        WriteStatus(exception.ToString());

    private static void WriteStatus(string message)
    {
        try
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Codex.SystemPerformance");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "widget-status.txt"), message);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
