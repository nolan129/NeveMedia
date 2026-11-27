using NeveMedia.Desktop.ViewModels;
var path = Path.Combine(Path.GetTempPath(), "nm-recycle-test-" + Guid.NewGuid().ToString("N") + ".txt");
File.WriteAllText(path, "x");
Console.WriteLine("exists before: " + File.Exists(path));
try { await new LibraryRecycleBin().RecycleAsync(path); Console.WriteLine("RecycleAsync OK"); }
catch (Exception e) { Console.WriteLine("RecycleAsync FAILED: " + e.GetType().Name + " 0x" + e.HResult.ToString("X") + " " + e.Message); }
Console.WriteLine("exists after: " + File.Exists(path));
