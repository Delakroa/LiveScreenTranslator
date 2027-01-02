namespace LiveScreenTranslator.Cloud;

internal interface ICloudTranslator
{
    Task<string> TranslateAsync(string model, string english, CancellationToken token,
        string? narratorGender = null, Func<bool>? canSend = null);
}

internal sealed record CloudModel(string Id, string Name);

internal enum CloudFailure { SignIn, Quota, Busy, Offline, Invalid, Region }

internal sealed class CloudException(CloudFailure kind, string message) : Exception(message)
{
    internal CloudFailure Kind { get; } = kind;
}
