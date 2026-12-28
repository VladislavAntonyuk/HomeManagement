using System.Text.Json;
using HomeManagement.Application.Workflows;

namespace HomeManagement.Tests;

public sealed class WorkflowRunTextTests
{
    // 0xFB bytes become "+" characters, which JSON escapes.
    private static readonly string Image = Convert.ToBase64String([.. Enumerable.Range(0, 3000).Select(x => (byte)(x % 3 == 0 ? 0xFB : x))]);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Shorten_NoText_IsNull(string? text) => Assert.Null(WorkflowRunText.Shorten(text));

    [Fact]
    public void Shorten_ShortText_StaysAsItIs()
    {
        const string text = """{"temperature":21.5,"snapshotUrl":"http://192.168.50.1:8080/api/events/1734.12-abc/snapshot.jpg"}""";
        Assert.Equal(text, WorkflowRunText.Shorten(text));
    }

    [Fact]
    public void Shorten_Base64_IsNeverKept()
    {
        Assert.Equal(WorkflowRunText.RemovedData, WorkflowRunText.Shorten(Image));
        Assert.Equal($"{WorkflowRunText.RemovedData}", WorkflowRunText.Shorten($"data:image/jpeg;base64,{Image}"));

        var json = JsonSerializer.Serialize(new { camera = "garden", image = Image });
        Assert.Contains("\\u002B", json);
        Assert.Equal($$"""{"camera":"garden","image":"{{WorkflowRunText.RemovedData}}"}""", WorkflowRunText.Shorten(json));
    }

    [Fact]
    public void Shorten_LongJson_BecomesReadableLines()
    {
        var json = JsonSerializer.Serialize(Enumerable.Range(0, 200).ToDictionary(x => $"key{x}", x => $"value {x}"));

        var text = WorkflowRunText.Shorten(json);

        Assert.StartsWith("key0: value 0", text);
        Assert.Equal(WorkflowRunText.MaxLength, text!.Length);
    }

    [Fact]
    public void Shorten_LongText_NeverCutsAnEmojiInHalf()
    {
        foreach (var prefix in new[] { "", "a" })
        {
            var text = WorkflowRunText.Shorten(prefix + string.Concat(Enumerable.Repeat("😀", 1000)));
            Assert.False(char.IsHighSurrogate(text![^2]));
            Assert.InRange(text.Length, WorkflowRunText.MaxLength - 1, WorkflowRunText.MaxLength);
        }
    }
}
