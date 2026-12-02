using MiniAec.Tray;

namespace MiniAec;

internal static class Program
{
  [STAThread]
  private static void Main()
  {
    using var singleInstanceMutex = new Mutex(
      initiallyOwned: true,
      name: @"Local\MiniAecNeon_SingleInstance",
      createdNew: out var createdNew);
    if (!createdNew)
    {
      return;
    }

    try
    {
      using var controller = new TrayController();
      controller.Run();
    }
    finally
    {
      try
      {
        singleInstanceMutex.ReleaseMutex();
      }
      catch (ApplicationException)
      {
      }
    }
  }
}
