// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;

namespace Pulse.Web.WebApp
{
  /// <summary>
  /// The drawing of the plant page is not valid or not safe. The message is returned to the client
  /// </summary>
  public class InvalidPlantSvgException : Exception
  {
    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="message">not null</param>
    /// <param name="innerException">nullable</param>
    public InvalidPlantSvgException (string message, Exception innerException = null)
      : base (message, innerException)
    {
    }
  }
}
