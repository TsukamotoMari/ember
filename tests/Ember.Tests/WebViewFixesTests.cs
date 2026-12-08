using System.Reflection;
using Ember.Core;

namespace Ember.Tests;

public class WebViewFixesTests
{
    /// <summary>Fails when a WebView2 SDK update renames the private member DetachHostWindowClose relies on.</summary>
    [Fact]
    public void Private_window_close_handler_still_exists_in_the_WebView2_SDK()
    {
        var field = WebViewFixes.FindBaseField();
        Assert.NotNull(field);
        var method = field!.FieldType.GetMethod(WebViewFixes.CloseHandlerName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        var parameters = method!.GetParameters();
        Assert.Equal(2, parameters.Length);
        Assert.Equal(typeof(object), parameters[0].ParameterType);
        Assert.Equal(typeof(object), parameters[1].ParameterType);
    }
}
