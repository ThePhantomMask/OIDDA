using FlaxEngine;
using OIDDA.Data;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Rule Exception class for the OIDDA system. It replaces the values of the <see cref="Rule"/> it belongs to while its condition is met,
/// and runs in the same systems as that rule.
/// </summary>
[Category(name: "OIDDA Data")]
public class RuleException : Rule
{
    public string RuleExceptionName;
    public ExceptionType RuleType;

    public override List<RuleException> RuleExceptions { get; set; }

    protected override bool FilterValuesByScore => false;
}
