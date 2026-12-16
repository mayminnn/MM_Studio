// Saves text to a local file. Chromium browsers (Chrome, Edge) open the native "Save As"
// dialog so the user picks the folder and file name; other browsers download the file to
// their download folder under suggestedName.
// Returns false when the user cancels the dialog.

type SaveFilePicker = (options: {
  suggestedName: string;
  types: { description: string; accept: Record<string, string[]> }[];
}) => Promise<{
  createWritable: () => Promise<{ write: (data: Blob) => Promise<void>; close: () => Promise<void> }>;
}>;

export async function saveFile(
  content: string,
  suggestedName: string,
  mime: string,
  extension: string,
  description: string
): Promise<boolean> {
  const blob = new Blob([content], { type: mime });
  const picker = (window as unknown as { showSaveFilePicker?: SaveFilePicker }).showSaveFilePicker;

  if (picker) {
    try {
      const handle = await picker({
        suggestedName,
        types: [{ description, accept: { [mime.split(";")[0]]: [extension] } }],
      });
      const writable = await handle.createWritable();
      await writable.write(blob);
      await writable.close();
      return true;
    } catch (err) {
      // User closed the dialog
      if (err instanceof DOMException && err.name === "AbortError") return false;
      throw err;
    }
  }

  const url = URL.createObjectURL(blob);
  const link = document.createElement("a");
  link.href = url;
  link.download = suggestedName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  URL.revokeObjectURL(url);
  return true;
}
