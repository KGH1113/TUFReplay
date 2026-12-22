using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace TUFReplay.Shared.Credentials;

// A generic credential in Windows Credential Manager, kept on this computer for this user.
internal sealed class WindowsCredentialStore : ICredentialStore
{
  private const uint GenericCredential = 1;
  private const uint PersistLocalMachine = 2;
  private const int NotFound = 1168;

  private readonly string _target;

  public WindowsCredentialStore(string account) => _target = "TUFReplay:" + account;

  public string Load()
  {
    if (!CredRead(_target, GenericCredential, 0, out IntPtr pointer))
    {
      int error = Marshal.GetLastWin32Error();
      return error == NotFound ? null : throw Failure("read", error);
    }
    try
    {
      Credential credential = Marshal.PtrToStructure<Credential>(pointer);
      if (credential.BlobSize > CredentialStore.MaximumBytes)
        throw new CredentialStoreException("The Windows credential is not one TUFReplay saved.");
      var bytes = new byte[credential.BlobSize];
      Marshal.Copy(credential.Blob, bytes, 0, bytes.Length);
      return Encoding.UTF8.GetString(bytes);
    }
    finally
    {
      CredFree(pointer);
    }
  }

  public void Save(string secret)
  {
    byte[] bytes = Encoding.UTF8.GetBytes(secret);
    IntPtr pointer = Marshal.AllocHGlobal(bytes.Length);
    try
    {
      Marshal.Copy(bytes, 0, pointer, bytes.Length);
      var credential = new Credential
      {
        Type = GenericCredential,
        TargetName = _target,
        BlobSize = (uint)bytes.Length,
        Blob = pointer,
        Persist = PersistLocalMachine,
        UserName = "TUFReplay",
      };
      if (!CredWrite(ref credential, 0))
        throw Failure("save", Marshal.GetLastWin32Error());
    }
    finally
    {
      for (int index = 0; index < bytes.Length; index++)
        Marshal.WriteByte(pointer, index, 0);
      Marshal.FreeHGlobal(pointer);
    }
  }

  public void Delete()
  {
    if (CredDelete(_target, GenericCredential, 0))
      return;
    int error = Marshal.GetLastWin32Error();
    if (error != NotFound)
      throw Failure("delete", error);
  }

  private static CredentialStoreException Failure(string action, int error) =>
    new CredentialStoreException("Windows Credential Manager could not " + action + " the item. error=" + error);

  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  private struct Credential
  {
    public uint Flags;
    public uint Type;
    public string TargetName;
    public string Comment;
    public FILETIME LastWritten;
    public uint BlobSize;
    public IntPtr Blob;
    public uint Persist;
    public uint AttributeCount;
    public IntPtr Attributes;
    public string TargetAlias;
    public string UserName;
  }

  [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
  private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

  [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
  private static extern bool CredWrite(ref Credential credential, uint flags);

  [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
  private static extern bool CredDelete(string target, uint type, uint flags);

  [DllImport("advapi32.dll")]
  private static extern void CredFree(IntPtr credential);
}
