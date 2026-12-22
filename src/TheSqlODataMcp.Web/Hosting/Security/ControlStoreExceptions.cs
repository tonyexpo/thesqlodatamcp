namespace TheSqlODataMcp.Web.Hosting.Security;

/// <summary>
/// The control store holds encrypted state but the master key that sealed it is missing or wrong (a restore without the key
/// file, a rotated or mistyped <c>Security:MasterKey</c>). The host never creates a new key over existing state: that would
/// make every signing key and token unreadable while looking healthy.
/// </summary>
public sealed class GatewayKeyMismatchException() : InvalidOperationException("The master key does not match the encrypted state in the control store.");

/// <summary>Another gateway process already owns this control store (v1 is single-instance).</summary>
public sealed class ControlStoreInUseException() : InvalidOperationException("Another gateway instance is using this control store.");
