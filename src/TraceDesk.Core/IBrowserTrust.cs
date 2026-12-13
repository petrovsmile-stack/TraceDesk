namespace TraceDesk.Core;

internal enum BrowserTrustState { Missing, Installed, External, Conflict }
internal enum BrowserTrustStore { Nss, MacKeychain }

internal interface IBrowserTrust
{
    BrowserTrustStore Kind { get; }
    string Location { get; }
    BrowserTrustState Read(byte[] certificate);
    void Change(byte[] certificate, bool install);
}
