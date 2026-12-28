// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading.Tasks;
using Lemoine.Extensions.Web.Responses;
using Lemoine.Model;
using Lemoine.ModelDAO;
using NUnit.Framework;
using Pulse.Web.User;

namespace Pulse.Web.UnitTests.User
{
  /// <summary>
  /// Unit tests of <see cref="UserChangePasswordService"/>
  /// </summary>
  public class UserChangePassword_UnitTest
  {
    const string SALT_KEY = "user.salt";
    const string LOGIN = "changepasswordtest";
    const string OLD_PASSWORD = "oldPassword";
    const string NEW_PASSWORD = "newPassword";

    static readonly string SALT = Convert.ToBase64String (new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 });

    /// <summary>
    /// With and without a salt: only the right old password is accepted,
    /// then the new password replaces it
    /// </summary>
    [TestCase (true)]
    [TestCase (false)]
    public async Task TestChangePassword (bool withSalt)
    {
      await RunAsync (withSalt ? SALT : "", OLD_PASSWORD, async () => {
        var initialPassword = await GetStoredPasswordAsync ();
        Assert.That (initialPassword, withSalt ? Is.Not.EqualTo (OLD_PASSWORD) : Is.EqualTo (OLD_PASSWORD));

        Assert.That (await ChangeAsync ("wrong", NEW_PASSWORD), Is.InstanceOf<ErrorDTO> ());
        Assert.That (await ChangeAsync ("", NEW_PASSWORD), Is.InstanceOf<ErrorDTO> ());
        Assert.That (await ChangeAsync (null, NEW_PASSWORD), Is.InstanceOf<ErrorDTO> ());
        Assert.That (await GetStoredPasswordAsync (), Is.EqualTo (initialPassword));

        Assert.That (await ChangeAsync (OLD_PASSWORD, NEW_PASSWORD), Is.InstanceOf<OkDTO> ());
        var newPassword = await GetStoredPasswordAsync ();
        Assert.Multiple (() => {
          Assert.That (newPassword, withSalt ? Is.Not.EqualTo (NEW_PASSWORD) : Is.EqualTo (NEW_PASSWORD));
          Assert.That (Password.IsMatch (NEW_PASSWORD, newPassword), Is.True);
          Assert.That (Password.IsMatch (OLD_PASSWORD, newPassword), Is.False);
        });
      });
    }

    /// <summary>
    /// A user without any password can set one
    /// </summary>
    [TestCase (true)]
    [TestCase (false)]
    public async Task TestNoInitialPassword (bool withSalt)
    {
      await RunAsync (withSalt ? SALT : "", "", async () => {
        Assert.That (await ChangeAsync ("wrong", NEW_PASSWORD), Is.InstanceOf<ErrorDTO> ());
        Assert.That (await ChangeAsync ("", NEW_PASSWORD), Is.InstanceOf<OkDTO> ());
        Assert.That (Password.IsMatch (NEW_PASSWORD, await GetStoredPasswordAsync ()), Is.True);
      });
    }

    async Task RunAsync (string salt, string initialPassword, Func<Task> test)
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (var transaction = session.BeginTransaction ()) {
        try {
          Lemoine.Info.ConfigSet.ForceValue (SALT_KEY, salt);
          var user = ModelDAOHelper.ModelFactory.CreateUser (LOGIN, initialPassword);
          user.Name = LOGIN;
          await ModelDAOHelper.DAOFactory.UserDAO.MakePersistentAsync (user);
          Reload (user);
          await test ();
        }
        finally {
          transaction.Rollback ();
          Lemoine.Info.ConfigSet.ResetForceValues ();
        }
      }
    }

    async Task<object> ChangeAsync (string oldPassword, string newPassword)
    {
      return await new UserChangePasswordService ().PostAsync (new UserChangePasswordPostDto {
        Login = LOGIN,
        OldPassword = oldPassword,
        NewPassword = newPassword
      });
    }

    async Task<string> GetStoredPasswordAsync ()
    {
      Reload (await ModelDAOHelper.DAOFactory.UserDAO.FindByLoginAsync (LOGIN));
      return (await ModelDAOHelper.DAOFactory.UserDAO.FindByLoginAsync (LOGIN)).Password;
    }

    /// <summary>
    /// Write the user and forget it, so that the next read gets the stored password
    /// </summary>
    static void Reload (IUser user)
    {
      ModelDAOHelper.DAOFactory.Flush ();
      ModelDAOHelper.DAOFactory.Evict (user);
    }
  }
}
