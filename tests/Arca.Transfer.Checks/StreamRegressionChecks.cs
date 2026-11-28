using AppPort.Core;

internal static class StreamRegressionChecks
{
    public static void Run(TransferChecks tests, OwnedFixture fixture)
    {
        tests.Run("ADS: unsupported-volume errors are accepted only with confirmed volume capability", () =>
        {
            AlternateDataStreams.ValidateInitialEnumerationFailure(38, () => throw new InvalidOperationException("EOF must not probe the volume."));
            AlternateDataStreams.ValidateInitialEnumerationFailure(87, () => false);
            ExpectFailure(87, () => true);
            ExpectFailure(87, () => null);
            ExpectFailure(5, () => throw new InvalidOperationException("Access denial must not be converted to unsupported streams."));
            ExpectFailure(2, () => false);
        });
        tests.Run("ADS: native volume capability agrees with actual named-stream support", () =>
        {
            var path = fixture.PathFor("native-stream-capability.bin");
            File.WriteAllBytes(path, [0, 1, 2]);
            var capability = AlternateDataStreams.SupportsNamedStreams(path);
            if (capability is null) throw new CheckSkippedException("本次环境无法读取测试卷能力；未假定不存在命名流。");
            if (capability == false)
            {
                if (AlternateDataStreams.Enumerate(path).Count != 0)
                    throw new InvalidOperationException("不支持命名流的卷返回了命名流。");
                return;
            }
            File.WriteAllBytes(path + ":ArcaCapability:$DATA", [3, 4, 5]);
            if (!AlternateDataStreams.Enumerate(path).Any(stream => stream.Name == ":ArcaCapability:$DATA" && stream.Length == 3))
                throw new InvalidOperationException("卷声明支持命名流，但测试流未被保留。");
        });
    }

    private static void ExpectFailure(int error, Func<bool?> capability)
    {
        try { AlternateDataStreams.ValidateInitialEnumerationFailure(error, capability); }
        catch (IOException) { return; }
        throw new InvalidOperationException($"Native error {error} was silently ignored.");
    }
}
