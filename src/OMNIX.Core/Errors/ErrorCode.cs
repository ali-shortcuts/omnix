namespace OMNIX.Core.Errors
{
    /// <summary>
    /// Layer 9 error codes — exactly the list mandated by the OMNIX master spec (Section 3, Layer 9).
    /// Never show a generic "check your internet" message unless the code really is NETWORK_ERROR.
    /// </summary>
    public enum ErrorCode
    {
        None = 0,
        INSTALL_ERROR,
        OFFICE_DETECTION_ERROR,
        REGISTRATION_ERROR,
        UI_ERROR,
        CORE_ERROR,
        NETWORK_ERROR,
        PROVIDER_ERROR,
        AUTH_ERROR,
        MODEL_ERROR,
        TIMEOUT,
        PRIVACY_BLOCKED
    }
}
