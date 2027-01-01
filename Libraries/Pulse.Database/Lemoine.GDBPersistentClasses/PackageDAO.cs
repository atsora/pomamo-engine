// Copyright (C) 2009-2023 Lemoine Automation Technologies
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Lemoine.Database.Persistent;
using Lemoine.Model;
using Lemoine.ModelDAO;
using NHibernate.Criterion;

namespace Lemoine.GDBPersistentClasses
{
  /// <summary>
  /// Implementation of <see cref="Lemoine.ModelDAO.IPackageDAO">IPackageDAO</see>
  /// </summary>
  public class PackageDAO
    : VersionableNHibernateDAO<Package, IPackage, int>
    , IPackageDAO
  {
    /// <summary>
    /// Find a plugin with its identifying name
    /// </summary>
    /// <param name="identifyingName"></param>
    /// <returns></returns>
    public IPackage FindByIdentifyingName(string identifyingName)
    {
      Debug.Assert(!string.IsNullOrEmpty(identifyingName), "name cannot be null or empty");
      
      return NHibernateHelper.GetCurrentSession()
        .CreateCriteria<IPackage>()
        .Add(Restrictions.Eq("IdentifyingName", identifyingName))
        .UniqueResult<IPackage>();
    }

    /// <summary>
    /// Find a package with its identifying name (asynchronous version)
    /// </summary>
    /// <param name="identifyingName">not null and not empty</param>
    /// <returns>null if there is no such package</returns>
    public async Task<IPackage> FindByIdentifyingNameAsync (string identifyingName)
    {
      Debug.Assert (!string.IsNullOrEmpty (identifyingName), "name cannot be null or empty");

      return await NHibernateHelper.GetCurrentSession ()
        .CreateCriteria<IPackage> ()
        .Add (Restrictions.Eq ("IdentifyingName", identifyingName))
        .UniqueResultAsync<IPackage> ();
    }
  }
}
