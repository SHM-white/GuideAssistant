using System.Collections.Generic;

namespace GuideAssistant.Services;

public class SubtitleData
{
    public int Page { get; set; } = 1;
    public long Cid { get; set; }
    public string Language { get; set; } = "";
    public List<SubtitleItem> Items { get; set; } = new();
}

public class SubtitleItem
{
    public double From { get; set; }
    public double To { get; set; }
    public string Content { get; set; } = string.Empty;
}
