namespace OpenVehicleLab.Core.Diagnostics.GuidedTests;

/// <param name="Name">For the result, such as "Idle".</param>
/// <param name="Instruction">What the person does.</param>
/// <param name="Duration">How long the step is held.</param>
/// <param name="While">The clock runs only while this is so. Null means that it always runs.</param>
/// <param name="Settle">Values from the first seconds are left out, because the engine is still changing.</param>
/// <param name="NeedsConfirm">The person presses a button when it is done, before the clock runs.</param>
public sealed record GuidedStep(string Name, string Instruction, TimeSpan Duration, GuidedRange? While, TimeSpan Settle, bool NeedsConfirm);
