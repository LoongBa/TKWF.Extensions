namespace TKWF.Ext.BlobStoring.Tests;

/// <summary>
/// BlobStoringOptions 测试——覆盖默认值验证与 v0.2.0 契约面（无 IsEnabled 死配置）。
/// </summary>
public class BlobStoringOptionsTests
{
    [Fact]
    public void Default_RootPath_IsBlobs()
    {
        var options = new BlobStoringOptions();
        Assert.Equal("./blobs", options.RootPath);
    }

    [Fact]
    public void Custom_RootPath_IsRespected()
    {
        var options = new BlobStoringOptions { RootPath = "/data/blobs" };
        Assert.Equal("/data/blobs", options.RootPath);
    }

    [Fact]
    public void BlobStoringOptions_DoesNotExpose_IsEnabled()
    {
        // v0.2.0 破坏性删除：启用通道 = 白名单 + registry.Enable，Options 不再承载 IsEnabled
        Assert.Null(typeof(BlobStoringOptions).GetProperty("IsEnabled"));
    }
}
