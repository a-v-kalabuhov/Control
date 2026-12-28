namespace Control.Core.Exceptions;

/// <summary>BL-21: число годных наладки уже вошло в закрытый сменный рапорт. Маппится на HTTP 409.</summary>
public sealed class SetupGoodLockedException : Exception
{
    public SetupGoodLockedException(string message) : base(message)
    {
    }
}
