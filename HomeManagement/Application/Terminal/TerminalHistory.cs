namespace HomeManagement.Application.Terminal;

/// <summary>
/// The end of a terminal's output, shown again when a browser comes back to the session.
/// </summary>
public sealed class TerminalHistory(int limit)
{
    // Twice the limit, so old output is dropped once in a while and not on every append.
    private readonly byte[] _buffer = new byte[limit * 2];
    private int _length;

    public ReadOnlyMemory<byte> Content => _buffer.AsMemory(Math.Max(0, _length - limit), Math.Min(_length, limit));

    public void Append(ReadOnlySpan<byte> output)
    {
        if (output.Length > limit)
        {
            output = output[^limit..];
        }

        if (_length + output.Length > _buffer.Length)
        {
            var kept = Content;
            kept.Span.CopyTo(_buffer);
            _length = kept.Length;
        }

        output.CopyTo(_buffer.AsSpan(_length));
        _length += output.Length;
    }
}
