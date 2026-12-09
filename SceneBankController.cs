namespace lifeviz;

[Flags]
internal enum SceneBankDirection : ushort
{
    None = 0,
    Down = 0x0002,
    Left = 0x0004,
    Right = 0x0008
}

internal sealed class SceneBankController
{
    private const uint ControllerCount = 4;
    private const SceneBankDirection Directions = SceneBankDirection.Down | SceneBankDirection.Left | SceneBankDirection.Right;
    private readonly Func<uint, SceneBankDirection?> _readButtons;
    private uint? _controller;
    private SceneBankDirection _previous;

    internal SceneBankController(Func<uint, SceneBankDirection?>? readButtons = null)
        => _readButtons = readButtons ?? ReadXInputButtons;

    internal SceneBankDirection Poll()
    {
        if (_controller is uint index && _readButtons(index) is SceneBankDirection buttons)
        {
            var pressed = buttons & Directions & ~_previous;
            _previous = buttons;
            if ((pressed & SceneBankDirection.Down) != 0) return SceneBankDirection.Down;
            if ((buttons & SceneBankDirection.Down) != 0) return SceneBankDirection.None;
            if ((pressed & SceneBankDirection.Left) != 0) return SceneBankDirection.Left;
            if ((pressed & SceneBankDirection.Right) != 0) return SceneBankDirection.Right;
            return SceneBankDirection.None;
        }

        _controller = null;
        for (uint candidate = 0; candidate < ControllerCount; candidate++)
        {
            if (_readButtons(candidate) is not SceneBankDirection connectedButtons) continue;
            _controller = candidate;
            _previous = connectedButtons;
            break;
        }

        // Establish a baseline on connection so a held button cannot change the show.
        return SceneBankDirection.None;
    }

    private static SceneBankDirection? ReadXInputButtons(uint index) =>
        (SceneBankDirection?)LiveVjController.ReadSlot(index) & Directions;
}
