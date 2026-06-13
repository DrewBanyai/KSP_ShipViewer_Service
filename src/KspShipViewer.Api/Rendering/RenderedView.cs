namespace KspShipViewer.Api.Rendering
{
    /// <summary>A single rendered camera angle produced by the worker.</summary>
    public sealed record RenderedView(string Name, byte[] Image);
}
