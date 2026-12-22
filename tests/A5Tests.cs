using System.Text.Json;
using Xunit;
using static VoxelBench.A5;
using static VoxelBench.Trace;

namespace VoxelBench.Tests;

public class A5Tests
{
    static readonly Scenario Room = new(2048, 4096, 1024);

    static A5.Measurement Case(string pattern, long access = 6000)
    {
        var key = new Features("bool", 8, 256, 64, "FullBool", "Read");
        var pairs = Enumerable.Range(0, 6).Select(i => new PairedSample(i % 2 == 0,
            new(12000, 0), new(1000, 0), new(2000, 128), new(access, 0), new(3000, 1024))).ToArray();
        return new(pattern, pattern, Seed(pattern).ToString(), key,
            new(1024, 1152, 128, 1152), new(128, 1152, 1024, 1400), 1000000000, pairs);
    }

    [Fact]
    public void ChargesAnalysisOnceAndRespectsReturnAndForecastHorizon()
    {
        var results = Simulate([Case("Compact"), Case("Layers")], Room, false);
        var oneWay = results[0];
        Assert.Equal("Binary", oneWay.Selected.Format);
        Assert.Equal(9000, oneWay.Selected.Ns);
        Assert.Equal(8000, oneWay.FixedTarget.Ns);
        Assert.Equal(1000, oneWay.ExtraNs);
        var back = results[1];
        Assert.Equal("FullBool", back.Selected.Format);
        Assert.Equal(13000, back.Selected.Ns);
        Assert.Equal(11000, back.FixedTarget.Ns);
        Assert.Equal("Verpasster Wechsel", back.Verdict);
        Assert.Equal(2000, back.ExtraNs);
        var longRead = Simulate([Case("Compact"), Case("Layers")], Room with { ExpectedOperations = 2048 }, false);
        Assert.True(longRead[1].Prediction.Switch);
        Assert.Equal(18000, longRead[1].Prediction.Change!.Ns);
        Assert.Equal(12000, longRead[1].Selected.Ns);
    }

    [Fact]
    public void NoLeakageAndNoTuningOnSmoke()
    {
        var train = Case("Compact");
        var test = Case("Layers", 20000);
        var wrong = Simulate([train, test], Room, false);
        Assert.Equal("Fehlwechsel", wrong[0].Verdict);
        Assert.Equal("Binary", wrong[0].Selected.Format);
        Assert.Equal(11000, wrong[0].ExtraNs);
        Assert.Equal(wrong[0].Prediction, Simulate([train, Case("Layers")], Room, false)[0].Prediction);
        Assert.All(Simulate([train, test], Room, true), r =>
        {
            Assert.False(r.Prediction.Switch);
            Assert.Contains("Smoke", r.Verdict);
        });
        Assert.Throws<InvalidDataException>(() => Simulate([train, test with { InputSha256 = train.InputSha256 }], Room, true));
        Assert.Throws<InvalidDataException>(() => Simulate([train, test with { TraceSha256 = train.TraceSha256 }], Room, true));
    }

    [Fact]
    public void BoundariesGapsAndChangingState()
    {
        var train = Case("Compact", 15000);
        var test = Case("Layers");
        var exact = new Scenario(128, 1152, 1024);
        var rows = Simulate([train, test], exact, false);
        Assert.True(rows[0].Prediction.Switch);
        Assert.False(rows[1].Prediction.Switch);
        Assert.Null(rows[1].Best);
        Assert.Equal("Kein Weg im Budget", rows[1].Verdict);
        Assert.False(rows[1].Selected.Fits);
        foreach (var limit in new[] { exact with { PeakBytes = 1151 }, exact with { HeldBytes = 127 },
                     exact with { ExpectedOperations = 0 } })
            Assert.False(Choose(test.Key, limit, false, false, [train]).Switch);
        Assert.False(Choose(test.Key, Room, false, false, []).Switch);
        Assert.False(Choose(test.Key, exact, false, false, [train with { Forward = null }]).Switch);
        var missing = Simulate([train, test with { Back = null }], Room, false)[0];
        Assert.Equal("Lücke", missing.Verdict);
        Assert.Null(missing.ExtraNs);
        var write = test.Key with { Workload = "Write" };
        Assert.False(Choose(write, exact with { ExpectedOperations = 512 }, false, false, [train with { Key = write }]).Switch);
        Assert.Throws<InvalidDataException>(() => Simulate([test], exact with { HeldBytes = 0 }, false));
    }

    [Fact]
    public void TiesAndDisagreementWithActualBudgetAreVisible()
    {
        var train = Case("Compact");
        var test = Case("Layers", 10000);
        var tied = Simulate([train, test], Room, false)[0];
        Assert.Equal("Optimal", tied.Verdict);
        Assert.Equal(1000, tied.ExtraNs);
        var underestimated = test with { Forward = new(1024, 1152, 128, 4097) };
        var violation = Simulate([train, underestimated], Room, false)[0];
        Assert.True(violation.Prediction.Switch);
        Assert.Equal("Budgetverletzung", violation.Verdict);
        Assert.Equal("FullBool", violation.Best);
        var ambiguous = Case("Random") with { Key = train.Key with { Changes = 66 } };
        Assert.False(Choose(test.Key with { Changes = 65 }, Room, false, false, [train, ambiguous]).Switch);
    }

    [Fact]
    public void StructuralMatchIsDeterministicAndRestrictedToSameType()
    {
        var train = Case("Compact");
        var far = Case("Random", 20000) with { Key = train.Key with { Changes = 800 } };
        var test = Case("Layers");
        var scattered = Case("Scattered") with { Key = test.Key with { Changes = 950 } };
        A5.Measurement[] samples = [train, far, test, scattered];
        var rows = Simulate(samples, Room, false);
        Assert.Equal(JsonSerializer.Serialize(rows), JsonSerializer.Serialize(Simulate([..samples.Reverse()], Room, false)));
        Assert.True(rows[0].Prediction.Switch);
        Assert.False(rows[2].Prediction.Switch);
        Assert.Throws<InvalidDataException>(() => Choose(test.Key with { From = "Flex" }, Room, false, false, []));
        Assert.Throws<InvalidDataException>(() => Choose(test.Key with { Type = "uint32", From = "Binary" }, Room, false, false, []));
        var material = test.Key with { Type = "uint32", From = "FullUInt32" };
        Assert.False(Choose(material, Room, false, false, [train]).Switch);
        Assert.Equal("Flex", Choose(material, Room, false, false, [train with { Key = material }]).Change!.Format);
        train.Pairs[0] = train.Pairs[0] with { Access = new(8800, 0) };
        Assert.False(Choose(test.Key, Room, false, false, [train]).Switch);
    }
}
