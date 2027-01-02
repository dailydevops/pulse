namespace NetEvolve.Pulse.Tests.Unit.AzureQueueStorage;

using System;
using System.Runtime.CompilerServices;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Internals;

[TestGroup("AzureQueueStorage")]
public sealed class AzureQueueStorageQueueBodyTests
{
    [Test]
    [Arguments("")]
    [Arguments("AQID")]
    [Arguments("AQI=")]
    [Arguments("AQ==")]
    [Arguments(" AQ I D\r\n\tBA== ")]
    public async Task Decode_Base64Text_ReturnsTheExactBytes(string text)
    {
        var bytes = Decode(null, text);

        _ = await Assert.That(bytes.AsSpan().SequenceEqual(Convert.FromBase64String(text))).IsTrue();
    }

    [Test]
    [Arguments("{\"id\":1}")]
    [Arguments("AQI")]
    [Arguments("AQ=I")]
    [Arguments("====")]
    [Arguments("AQID====")]
    public async Task Decode_NoBase64Text_ReturnsNoBody(string text) =>
        _ = await Assert.That(Decode(null, text)).IsEmpty();

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "Decode")]
    private static extern byte[] Decode(AzureQueueStorageQueueReceiver? receiver, string text);
}
