namespace Wintime.Control.DemoTools;

/// <summary>Ошибка утилиты: сообщение называет смену и шаг, на котором остановился прогон.</summary>
public sealed class DemoToolsException : Exception
{
    public DemoToolsException(string message) : base(message) { }
    public DemoToolsException(string message, Exception inner) : base(message, inner) { }
}
