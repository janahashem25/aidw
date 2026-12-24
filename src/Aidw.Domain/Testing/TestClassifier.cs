namespace Aidw.Domain.Testing;

public enum TestOutcome { Passed, Failed, Skipped, NotRun }

public enum TestClassification { Pass, Regression, PreExisting, Fixed, New, Flaky, Skipped }

/// <summary>Compares a candidate test run against the double baseline run of the base commit.</summary>
public static class TestClassifier
{
    public static IReadOnlyDictionary<string, TestClassification> Classify(
        IReadOnlyDictionary<string, TestOutcome> baselineRun1,
        IReadOnlyDictionary<string, TestOutcome> baselineRun2,
        IReadOnlyDictionary<string, TestOutcome> candidate)
    {
        var result = new Dictionary<string, TestClassification>(StringComparer.Ordinal);
        foreach (var (name, outcome) in candidate)
        {
            var in1 = baselineRun1.TryGetValue(name, out var b1);
            var in2 = baselineRun2.TryGetValue(name, out var b2);

            if (!in1 && !in2) { result[name] = TestClassification.New; continue; }
            if (in1 != in2 || IsPass(b1) != IsPass(b2)) { result[name] = TestClassification.Flaky; continue; }
            if (outcome == TestOutcome.Skipped) { result[name] = TestClassification.Skipped; continue; }

            var basePassed = IsPass(b1);
            var nowPassed = outcome == TestOutcome.Passed;
            result[name] = (basePassed, nowPassed) switch
            {
                (true, true) => TestClassification.Pass,
                (true, false) => TestClassification.Regression,
                (false, false) => TestClassification.PreExisting,
                (false, true) => TestClassification.Fixed,
            };
        }

        // A test that existed and passed at baseline but is missing from the candidate run counts as a regression.
        foreach (var (name, b1) in baselineRun1)
            if (!candidate.ContainsKey(name) && baselineRun2.TryGetValue(name, out var b2) && IsPass(b1) && IsPass(b2))
                result[name] = TestClassification.Regression;

        return result;
    }

    private static bool IsPass(TestOutcome o) => o == TestOutcome.Passed;
}
