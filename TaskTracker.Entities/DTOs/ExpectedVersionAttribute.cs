using System.ComponentModel.DataAnnotations;

namespace TaskTracker.Entities.DTOs;

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class ExpectedVersionAttribute : ValidationAttribute
{
    // A value-type request member uses this sentinel when omitted. Version zero is valid.
    public const long Missing = -1;

    public ExpectedVersionAttribute() : base("version_required") { }

    public override bool IsValid(object? value) => value is long version && version >= 0;
}
