namespace Control.Core.Constants;

/// <summary>Платный тип коннектора: код, название для пользователя и признак, что bootstrap несёт настройки шаблона.</summary>
public sealed record LicensedConnectorType(string Code, string DisplayName, bool SendsTemplateConfig);

/// <summary>Единственный список лицензируемых типов коннекторов. Коды сравниваются с учётом регистра.</summary>
public static class LicensedConnectorTypes
{
    public const string UsrModbus = "usr-modbus";
    public const string KemroOpc = "kemro-opc";
    public const string OpcUa = "opc-ua";

    /// <summary>Типы в порядке показа.</summary>
    public static IReadOnlyList<LicensedConnectorType> All { get; } =
    [
        new(UsrModbus, "USR-Modbus", SendsTemplateConfig: false),
        new(KemroOpc, "KEBA", SendsTemplateConfig: true),
        new(OpcUa, "OPC UA", SendsTemplateConfig: true),
    ];

    public static LicensedConnectorType? Find(string? code) =>
        All.FirstOrDefault(t => string.Equals(t.Code, code, StringComparison.Ordinal));
}
