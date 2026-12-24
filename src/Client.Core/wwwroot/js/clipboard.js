// Copies text to the clipboard. Returns false where the Clipboard API is unavailable
// (it requires a secure context: HTTPS or localhost), so the caller can ask the user to copy manually.
export async function copyText(text) {
    try {
        await navigator.clipboard.writeText(text);
        return true;
    } catch {
        return false;
    }
}
