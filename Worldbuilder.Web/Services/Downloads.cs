using Microsoft.JSInterop;

namespace Worldbuilder.Web.Services;

/// <summary>Hands text to the browser to save as a file, or to put on the clipboard.</summary>
public class Downloads(IJSRuntime js)
{
    private IJSObjectReference module;

    public async Task SaveText(string filename, string text, string mime = "text/plain")
    {
        module ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/download.js");
        await module.InvokeVoidAsync("downloadText", filename, text, mime);
    }

    /// <summary>Copies text to the clipboard. Returns false if the browser would not allow it.</summary>
    public async Task<bool> CopyText(string text)
    {
        module ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/download.js");
        return await module.InvokeAsync<bool>("copyText", text);
    }
}
