using System;
using System.Runtime.InteropServices;
using System.Text;

namespace TUFReplay.Shared.Credentials;

// libsecret talks to the desktop's Secret Service on the session bus. Only the account name is
// searchable. The password goes in the default collection, never in the item's attributes.
internal sealed class LinuxSecretService : ICredentialStore
{
  private const string Secret = "libsecret-1.so.0";
  private const string Glib = "libglib-2.0.so.0";
  private static readonly byte[] Attribute = Encoding.UTF8.GetBytes("tufreplay-account\0");
  private readonly byte[] _account;

  public LinuxSecretService(string account) => _account = Encoding.UTF8.GetBytes(account + "\0");

  public string Load() =>
    WithAttributes(attributes =>
    {
      IntPtr password = secret_password_lookupv_sync(IntPtr.Zero, attributes, IntPtr.Zero, out IntPtr error);
      Check(error);
      if (password == IntPtr.Zero)
        return null;
      try
      {
        return Marshal.PtrToStringUTF8(password);
      }
      finally
      {
        secret_password_free(password);
      }
    });

  public void Save(string secret) =>
    WithAttributes(attributes =>
    {
      int saved = secret_password_storev_sync(
        IntPtr.Zero,
        attributes,
        IntPtr.Zero,
        "TUFReplay",
        secret,
        IntPtr.Zero,
        IntPtr.Zero
      );
      if (saved == 0)
        throw new CredentialStoreException("Secret Service could not save the item.");
      return saved;
    });

  public void Delete() =>
    WithAttributes(attributes =>
    {
      // False with no error means there was no matching item.
      int removed = secret_password_clearv_sync(IntPtr.Zero, attributes, IntPtr.Zero, out IntPtr error);
      Check(error);
      return removed;
    });

  // Use the non-variadic API. GLib borrows both strings for the lifetime of the table.
  private unsafe T WithAttributes<T>(Func<IntPtr, T> action)
  {
    try
    {
      fixed (
        byte* key = Attribute,
          value = _account
      )
      {
        IntPtr attributes = g_hash_table_new(IntPtr.Zero, IntPtr.Zero);
        try
        {
          g_hash_table_insert(attributes, key, value);
          return action(attributes);
        }
        finally
        {
          g_hash_table_unref(attributes);
        }
      }
    }
    catch (Exception exception)
      when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
    {
      throw new CredentialStoreException("Secret Service is not installed.");
    }
  }

  private static void Check(IntPtr error)
  {
    if (error == IntPtr.Zero)
      return;
    g_error_free(error);
    throw new CredentialStoreException("Secret Service could not access the item.");
  }

  [DllImport(Secret)]
  private static extern IntPtr secret_password_lookupv_sync(
    IntPtr schema,
    IntPtr attributes,
    IntPtr cancellable,
    out IntPtr error
  );

  [DllImport(Secret)]
  private static extern int secret_password_storev_sync(
    IntPtr schema,
    IntPtr attributes,
    IntPtr collection,
    string label,
    string password,
    IntPtr cancellable,
    IntPtr error
  );

  [DllImport(Secret)]
  private static extern int secret_password_clearv_sync(
    IntPtr schema,
    IntPtr attributes,
    IntPtr cancellable,
    out IntPtr error
  );

  [DllImport(Secret)]
  private static extern void secret_password_free(IntPtr password);

  [DllImport(Glib)]
  private static extern IntPtr g_hash_table_new(IntPtr hash, IntPtr equal);

  [DllImport(Glib)]
  private static extern unsafe int g_hash_table_insert(IntPtr table, byte* key, byte* value);

  [DllImport(Glib)]
  private static extern void g_hash_table_unref(IntPtr table);

  [DllImport(Glib)]
  private static extern void g_error_free(IntPtr error);
}
