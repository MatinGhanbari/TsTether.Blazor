using TsTether.Blazor.Runtime;

namespace TsTether.Sample.Client.Components;

public sealed record ChartPoint(string Label, double Value);

[JsContract(ModulePath = "Components/RealtimeChart.razor.ts", EventsType = typeof(IRealtimeChartEvents))]
public interface IRealtimeChartJs
{
    ValueTask SetData(ChartPoint[] points, string title, string strokeColor);
    ValueTask AppendPoint(ChartPoint point, int maxPoints);
    ValueTask SelectPoint(int index);
}

[JsEvents]
public interface IRealtimeChartEvents
{
    Task OnPointSelected(int index, double value);
}
