using System;
using System.Reflection;
using System.Threading;
using System.Windows.Controls;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

public sealed class BaseWinCloseActionT
{
    [Theory]
    [InlineData("Common.Close", true)]
    [InlineData("Common.Cancel", true)]
    [InlineData("Common.OK", true)]
    [InlineData("Common.Save", false)]
    [InlineData("Common.Preview", false)]
    public void Central_close_bar_recognizes_existing_close_actions(string key, bool expected)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var button = new Button { Tag = key };
                var method = typeof(BaseWin).GetMethod(
                    "IsCloseAction",
                    BindingFlags.NonPublic | BindingFlags.Static);

                Assert.NotNull(method);
                var actual = Assert.IsType<bool>(method!.Invoke(null, new object[] { button }));
                Assert.Equal(expected, actual);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "WPF close-action test timed out.");
        if (failure != null)
            throw new InvalidOperationException("WPF close-action test failed.", failure);
    }

    [Theory]
    [InlineData("BtnClose", true)]
    [InlineData("BtnCancel", true)]
    [InlineData("BtnSave", false)]
    public void Central_close_bar_recognizes_code_named_actions(string name, bool expected)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var button = new Button { Name = name };
                var method = typeof(BaseWin).GetMethod(
                    "IsCloseAction",
                    BindingFlags.NonPublic | BindingFlags.Static);

                Assert.NotNull(method);
                var actual = Assert.IsType<bool>(method!.Invoke(null, new object[] { button }));
                Assert.Equal(expected, actual);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "WPF close-action test timed out.");
        if (failure != null)
            throw new InvalidOperationException("WPF close-action test failed.", failure);
    }
}
