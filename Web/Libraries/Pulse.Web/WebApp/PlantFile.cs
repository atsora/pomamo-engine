// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lemoine.Core.Log;

namespace Pulse.Web.WebApp
{
  /// <summary>
  /// Drawing of the plant page in the directory of the web app: images/plant.svg
  ///
  /// The installers of the web app keep this file at an upgrade
  /// </summary>
  internal sealed class PlantFile
  {
    static readonly ILog log = LogManager.GetLogger (typeof (PlantFile).FullName);

    const string FILE_NAME = "plant.svg";
    const int MAX_BACKUPS = 10;

    static readonly SemaphoreSlim s_semaphore = new SemaphoreSlim (1, 1);

    readonly string m_directory;

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="imagesDirectory">existing directory images of the web app</param>
    internal PlantFile (string imagesDirectory)
    {
      m_directory = imagesDirectory;
    }

    /// <summary>
    /// Full path of the drawing
    /// </summary>
    public string Path => System.IO.Path.Combine (m_directory, FILE_NAME);

    /// <summary>
    /// Is there already a drawing?
    /// </summary>
    public bool Exists => File.Exists (Path);

    /// <summary>
    /// Find the drawing of the web app that is installed on this computer
    /// </summary>
    /// <returns>null if the web app is not installed on this computer</returns>
    public static PlantFile Find ()
    {
      var webAppDirectory = Lemoine.Info.PulseInfo.WebAppInstallationDirectory;
      if (string.IsNullOrEmpty (webAppDirectory)) {
        return null;
      }
      var imagesDirectory = System.IO.Path.Combine (webAppDirectory, "images");
      if (!Directory.Exists (imagesDirectory)) {
        log.Warn ($"Find: {imagesDirectory} does not exist");
        return null;
      }
      return new PlantFile (imagesDirectory);
    }

    /// <summary>
    /// Replace the drawing, the previous one being kept in plant-{UTC date/time}.svg (the 10 most recent ones)
    ///
    /// The new content is written in a temporary file first: a browser never gets a partial drawing
    /// </summary>
    /// <param name="content">not null</param>
    /// <returns>file name of the copy of the previous drawing, null if there was none</returns>
    public async Task<string> ReplaceAsync (byte[] content)
    {
      await s_semaphore.WaitAsync ();
      try {
        var temporaryPath = System.IO.Path.Combine (m_directory, $"{FILE_NAME}.{Guid.NewGuid ():N}.tmp");
        try {
          await File.WriteAllBytesAsync (temporaryPath, content);
          if (!Exists) {
            File.Move (temporaryPath, Path);
            return null;
          }
          var backup = $"plant-{DateTime.UtcNow:yyyyMMddHHmmssfff}.svg";
          File.Copy (Path, System.IO.Path.Combine (m_directory, backup));
          File.Move (temporaryPath, Path, overwrite: true);
          PurgeBackups ();
          return backup;
        }
        finally {
          File.Delete (temporaryPath); // No exception if it was moved
        }
      }
      finally {
        s_semaphore.Release ();
      }
    }

    void PurgeBackups ()
    {
      var obsoletes = Directory.GetFiles (m_directory, "plant-*.svg")
        .Where (x => IsBackup (System.IO.Path.GetFileNameWithoutExtension (x)))
        .OrderByDescending (x => x, StringComparer.Ordinal)
        .Skip (MAX_BACKUPS);
      foreach (var obsolete in obsoletes) {
        try {
          File.Delete (obsolete);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
          log.Warn ($"PurgeBackups: {obsolete} could not be deleted", ex);
        }
      }
    }

    // plant-icon.svg is an image of the web app
    static bool IsBackup (string name)
    {
      var suffix = name.Substring ("plant-".Length);
      return 17 == suffix.Length && suffix.All (c => '0' <= c && c <= '9');
    }
  }
}
