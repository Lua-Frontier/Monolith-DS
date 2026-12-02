namespace Content.Server._LuaM.Body;

// -- Кровь не восполняется извне: пакетами крови, физраствором и другими реагентами с ModifyBloodLevel.
// -- Естественное восстановление крови работает как обычно
[RegisterComponent]
public sealed partial class NoExternalBloodRestoreComponent : Component;
