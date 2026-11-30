using System.Runtime.InteropServices;
using Tavi.Application.Ports;
using Tavi.Windows.Native;

namespace Tavi.Windows.Launching;

/// <summary>
/// The standard Windows credential dialog (CredUIPromptForWindowsCredentialsW). The "save" option is never offered,
/// the password stays in unmanaged memory until copied into a char buffer that the lease zeroes, and the unmanaged
/// copies are wiped immediately. Nothing is logged or persisted; the prompt runs on its own thread so the dock stays responsive.
/// </summary>
public sealed class WindowsCredentialPrompt : ICredentialPrompt
{
    private const uint CreduiwinGeneric = 0x1;
    private const int ErrorCancelled = 1223;
    private const int MaxUser = 513, MaxDomain = 256, MaxPassword = 257;

    public Task<CredentialLease?> PromptAsync(CredentialPromptRequest request, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<CredentialLease?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                tcs.SetResult(PromptOnThread(request));
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ExternalException)
            {
                tcs.SetException(ex);
            }
        }) { IsBackground = true, Name = "Tavi.CredentialPrompt" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task.WaitAsync(cancellationToken);
    }

    private static CredentialLease? PromptOnThread(CredentialPromptRequest request)
    {
        var info = new CredUiInfo
        {
            Size = Marshal.SizeOf<CredUiInfo>(), Parent = request.OwnerHwnd, Caption = request.Caption, Message = request.Message, Banner = 0,
        };

        var prefill = PackHint(request.UsernameHint, out var prefillSize);
        uint package = 0;
        var save = false;
        nint outBuffer = 0;
        uint outSize = 0;
        try
        {
            var result = NativeMethods.CredUIPromptForWindowsCredentialsW(ref info, 0, ref package, prefill, prefillSize, out outBuffer, out outSize, ref save, CreduiwinGeneric);
            if (result == ErrorCancelled) return null;
            if (result != 0) throw new ExternalException("The credential dialog failed.", result);
            return Unpack(outBuffer, outSize);
        }
        finally
        {
            if (outBuffer != 0)
            {
                NativeMethods.ZeroMemory(outBuffer, outSize);
                NativeMethods.CoTaskMemFree(outBuffer);
            }

            if (prefill != 0) Marshal.FreeHGlobal(prefill);
        }
    }

    private static nint PackHint(string? hint, out uint size)
    {
        size = 0;
        if (string.IsNullOrWhiteSpace(hint)) return 0;
        NativeMethods.CredPackAuthenticationBufferW(0, hint, "", 0, ref size);
        if (size == 0) return 0;
        var buffer = Marshal.AllocHGlobal((int)size);
        if (NativeMethods.CredPackAuthenticationBufferW(0, hint, "", buffer, ref size)) return buffer;
        Marshal.FreeHGlobal(buffer);
        size = 0;
        return 0;
    }

    private static CredentialLease? Unpack(nint buffer, uint size)
    {
        uint userChars = MaxUser, domainChars = MaxDomain, passwordChars = MaxPassword;
        var user = Marshal.AllocHGlobal((int)userChars * 2);
        var domain = Marshal.AllocHGlobal((int)domainChars * 2);
        var password = Marshal.AllocHGlobal((int)passwordChars * 2);
        try
        {
            if (!NativeMethods.CredUnPackAuthenticationBufferW(0, buffer, size, user, ref userChars, domain, ref domainChars, password, ref passwordChars))
            {
                var error = NativeMethods.Win32Error;
                throw new ExternalException("The credentials could not be read.", error);
            }

            var userName = Marshal.PtrToStringUni(user, Math.Max((int)userChars - 1, 0));
            var domainName = Marshal.PtrToStringUni(domain, Math.Max((int)domainChars - 1, 0));
            var secret = new char[Math.Max((int)passwordChars - 1, 0)];
            Marshal.Copy(password, secret, 0, secret.Length);
            var full = string.IsNullOrEmpty(domainName) || userName!.Contains('\\') || userName.Contains('@') ? userName! : domainName + "\\" + userName;
            return new CredentialLease(full, secret);
        }
        finally
        {
            NativeMethods.ZeroMemory(password, (nuint)(MaxPassword * 2));
            Marshal.FreeHGlobal(user);
            Marshal.FreeHGlobal(domain);
            Marshal.FreeHGlobal(password);
        }
    }
}
