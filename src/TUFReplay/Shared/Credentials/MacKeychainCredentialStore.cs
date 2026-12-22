using System;
using System.Runtime.InteropServices;
using System.Text;

namespace TUFReplay.Shared.Credentials;

// A generic password in the login keychain, shown in Keychain Access under the service name.
internal sealed class MacKeychainCredentialStore : ICredentialStore
{
  private const string Security = "/System/Library/Frameworks/Security.framework/Security";
  private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
  private const int ItemNotFound = -25300;

  private readonly byte[] _service = Encoding.UTF8.GetBytes("dev.impl1113.TUFReplay");
  private readonly byte[] _account;

  public MacKeychainCredentialStore(string account) => _account = Encoding.UTF8.GetBytes(account);

  public string Load()
  {
    int status = Find(out uint length, out IntPtr data, out IntPtr item);
    if (status == ItemNotFound)
      return null;
    Check(status, "read");
    try
    {
      if (length > CredentialStore.MaximumBytes)
        throw new CredentialStoreException("The Keychain item is not one TUFReplay saved.");
      var bytes = new byte[length];
      Marshal.Copy(data, bytes, 0, bytes.Length);
      return Encoding.UTF8.GetString(bytes);
    }
    finally
    {
      SecKeychainItemFreeContent(IntPtr.Zero, data);
      CFRelease(item);
    }
  }

  public void Save(string secret)
  {
    byte[] bytes = Encoding.UTF8.GetBytes(secret);
    int status = Find(out _, out IntPtr data, out IntPtr item);
    if (status == ItemNotFound)
    {
      status = SecKeychainAddGenericPassword(
        IntPtr.Zero,
        (uint)_service.Length,
        _service,
        (uint)_account.Length,
        _account,
        (uint)bytes.Length,
        bytes,
        out item
      );
      Check(status, "save");
      CFRelease(item);
      return;
    }
    Check(status, "save");
    try
    {
      Check(SecKeychainItemModifyAttributesAndData(item, IntPtr.Zero, (uint)bytes.Length, bytes), "save");
    }
    finally
    {
      SecKeychainItemFreeContent(IntPtr.Zero, data);
      CFRelease(item);
    }
  }

  public void Delete()
  {
    int status = Find(out _, out IntPtr data, out IntPtr item);
    if (status == ItemNotFound)
      return;
    Check(status, "delete");
    try
    {
      Check(SecKeychainItemDelete(item), "delete");
    }
    finally
    {
      SecKeychainItemFreeContent(IntPtr.Zero, data);
      CFRelease(item);
    }
  }

  private int Find(out uint length, out IntPtr data, out IntPtr item) =>
    SecKeychainFindGenericPassword(
      IntPtr.Zero,
      (uint)_service.Length,
      _service,
      (uint)_account.Length,
      _account,
      out length,
      out data,
      out item
    );

  private static void Check(int status, string action)
  {
    if (status != 0)
      throw new CredentialStoreException("macOS Keychain could not " + action + " the item. status=" + status);
  }

  [DllImport(Security)]
  private static extern int SecKeychainFindGenericPassword(
    IntPtr keychain,
    uint serviceLength,
    byte[] service,
    uint accountLength,
    byte[] account,
    out uint passwordLength,
    out IntPtr password,
    out IntPtr item
  );

  [DllImport(Security)]
  private static extern int SecKeychainAddGenericPassword(
    IntPtr keychain,
    uint serviceLength,
    byte[] service,
    uint accountLength,
    byte[] account,
    uint passwordLength,
    byte[] password,
    out IntPtr item
  );

  [DllImport(Security)]
  private static extern int SecKeychainItemModifyAttributesAndData(
    IntPtr item,
    IntPtr attributes,
    uint length,
    byte[] data
  );

  [DllImport(Security)]
  private static extern int SecKeychainItemDelete(IntPtr item);

  [DllImport(Security)]
  private static extern int SecKeychainItemFreeContent(IntPtr attributes, IntPtr data);

  [DllImport(CoreFoundation)]
  private static extern void CFRelease(IntPtr value);
}
