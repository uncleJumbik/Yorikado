using System;
using System.IO;

// The entry-point test copies this probe to its own disposable directory.
File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "launches.txt"), "start" + Environment.NewLine);
