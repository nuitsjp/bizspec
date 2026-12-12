namespace BizSpec.Core.Models;

public sealed class ScreenLayout
{
    public List<ScreenItemPosition> Items { get; set; } = [];
}

public sealed class ScreenItemPosition
{
    public string System { get; set; } = "";
    public string Ui { get; set; } = "";
    public string Screen { get; set; } = "";
    public string Item { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
}
