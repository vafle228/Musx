using System.Text;
using AwesomeAssertions;
using NUnit.Framework;

namespace Musx.RecordingPilot.Tests;

[TestFixture]
public sealed class AudioToolsTests
{
    [TestCase("not-json")]
    [TestCase("[]")]
    [TestCase("{}")]
    [TestCase("""{"fingerprint":null}""")]
    [TestCase("""{"fingerprint":[]}""")]
    [TestCase("""{"fingerprint":"1"}""")]
    [TestCase("""{"fingerprint":[1,-2]}""")]
    [TestCase("""{"fingerprint":[4294967296]}""")]
    public void ParseFingerprint_RejectsInvalidData_WhenToolOutputIsUnusable(string output)
    {
        var bytes = Encoding.UTF8.GetBytes(output);

        var parse = () => AudioTools.ParseFingerprint(bytes);

        parse.Should().Throw<InvalidDataException>().WithMessage("*fpcalc*");
    }

    [Test]
    public void ParseFingerprint_KeepsUnsignedValues_WhenToolReturnsRawFingerprint()
    {
        var bytes = """{"duration":0.0,"fingerprint":[0,4294967295]}"""u8.ToArray();

        var result = AudioTools.ParseFingerprint(bytes);

        result.Should().Equal(0u, uint.MaxValue);
    }
}
