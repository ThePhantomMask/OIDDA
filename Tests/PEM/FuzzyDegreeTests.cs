#if PEM
using System;
using System.Collections.Generic;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// Fuzzy logic: how much a condition is met.
static partial class PemTests
{
    static void FuzzyDegreeTests()
    {
        Check("FUZZY A1 off by default, with sharp thresholds", !new OIDDAConfig().UseFuzzyLogic && new ConditionClause().FuzzyMargin == 0f && new ExperienceClause().FuzzyMargin == 0f);
    }
}
#endif
