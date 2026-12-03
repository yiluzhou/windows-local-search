<p align="center"><img src="src/web/public/logo-256.png" width="96" alt="Local Search logo"></p>

<h1 align="center">Windows Local Search</h1>

<p align="center"><b>Find any file on your PC by name, by what's inside it, or by describing it in your own words.</b><br>
Everything runs on your own computer, on the CPU. No GPU, no cloud account, no uploads.</p>

---

## What you can do

| | |
|---|---|
| 🔎 **Instant search** | Results appear as you type. Matches file names, folders, and the text inside PDF, Word, PowerPoint, Excel, text, HTML and code files. |
| ✨ **Search by description** | Type what you remember, e.g. *"two adults holding a baby on a sofa"*, *"dog playing on the beach"*, *"slides about neural networks from 2017"*. English and Chinese both work (*"去年海边的照片"*). |
| 🖼️ **Photos** | A timeline of all your pictures, a full-screen viewer, **Find similar** for any photo, and search by image: drag, paste or upload a picture to find look-alikes. |
| 🔤 **Text in images** | Screenshots, scanned documents and photos of receipts are read with the OCR built into Windows, so the words in them become searchable. |
| 📄 **Documents** | Browse PDFs, Word files, slides and spreadsheets. The preview pane highlights your search terms and jumps to the matching PDF page. |
| 🧹 **Duplicates** | Finds identical files saved in more than one place and shows how much space they take. |
| 🔒 **Private** | The index, thumbnails and AI models stay in your user folder. Nothing is ever sent anywhere. |

## Install

1. Download **`WindowsLocalSearch-win-Setup.exe`** from the [latest release](https://github.com/yiluzhou/windows-local-search/releases/latest).
2. Run it. Installation takes a few seconds, doesn't need administrator rights, and adds Local Search to the Start menu and desktop.
3. Local Search opens and walks you through a short setup:
   - **Choose folders.** Pictures, Documents and Desktop are suggested, and you can add any other folder or drive.
   - **Turn on AI search (optional, recommended).** This downloads the AI models once, about 0.8 GB for photos and documents.
   - **Start searching.** Indexing runs in the background and results improve as it goes.

**Requirements:** Windows 10 (version 2004 or later) or Windows 11, 64-bit, 8 GB RAM recommended. No graphics card is needed.

> **"Windows protected your PC" message?** Early releases aren't code-signed yet. Click **More info**, then **Run anyway**.

Prefer not to install? Download **`WindowsLocalSearch-win-Portable.zip`**, extract it anywhere, and run `LocalSearch.exe`.

Local Search updates itself in the background. Updates are installed the next time you restart the app.

## Searching

- **Press `Ctrl` + `Alt` + `Space` anywhere** to bring up Local Search. Inside the app, press `/` or `Ctrl` + `K` to jump to the search box.
- Type normally. Local Search understands both file names and plain language, and shows how it understood you as chips under the search box:

  `🖼 Images` · `📅 2019` · `✨ "two adults holding a baby on a sofa"`

  Click **×** on a chip to loosen the search.
- Use the tabs to switch between **All**, **Images**, **Documents**, **Videos** and **Other**. Use the sort menu to show the newest, oldest or largest files first.
- **Click** a document to preview it, **double-click** or press `Enter` to open it. Hover a result to **open**, **show in folder** or **copy its path**.
- **Click** a photo for the full-screen viewer: `←` `→` browse, `I` shows details, recognized text and similar photos.

### Handy search phrases

| You type | It finds |
|---|---|
| `invoice` | Files with "invoice" in their name or text |
| `photos of a birthday cake` | Pictures that look like a birthday cake |
| `screenshots with error messages` | Screenshots whose image or text mentions errors |
| `pdf about protein folding from 2018` | PDFs on that topic, modified or taken in 2018 |
| `slides in the Teaching folder` | Presentations inside any folder named "Teaching" |
| `"exact phrase"` | Text containing exactly that phrase |
| `report -draft` | "report", but not files with "draft" in the name |
| `ext:docx after:2020-06 size:>5mb` | Advanced filters (also `type:image`, `before:`, `in:"Folder"`) |
| `合同` · `去年的照片` · `截图` | Chinese works everywhere too |

## AI features

All models run on your CPU with ONNX Runtime. You turn each one on or off in **Settings → AI features**.

| Feature | Model | Download | What it adds |
|---|---|---|---|
| Image understanding | SigLIP 2 (Google, Apache-2.0) | ~690 MB | Search photos by description, find similar, detect images that contain text |
| Document understanding | multilingual-E5 small (MIT) | ~135 MB | Find documents by meaning, in 90+ languages |
| Photo descriptions | Florence-2 base (Microsoft, MIT) | ~1.1 GB | Writes a short description of each photo for more precise searches. Slow on CPU, so it runs when your PC is idle. |
| Text in images | Windows OCR (built in) | — | Reads text in screenshots, scans and photos of documents |

The first full index of a large photo library takes a while on CPU, typically 30–90 minutes per 10,000 photos depending on your PC. You can keep working: indexing runs at low priority, and **Indexing → CPU usage** lets you choose *Eco*, *Balanced* or *Fast*.

## Privacy

- Local Search only reads the folders you choose. It never changes, moves or uploads your files.
- The app only talks to the internet when you ask it to download an AI model (from Hugging Face) and to check for app updates (on GitHub).
- The app is served only to your own PC (`127.0.0.1`) and requires a session started from the app itself, so other users and websites can't use it.
- Search history can be turned off and cleared in **Settings → Privacy**.
- Uninstalling removes the index, thumbnails, models and logs.

## FAQ

**Where is my data stored?** In `%LOCALAPPDATA%\LocalSearch`. It can be rebuilt at any time; deleting it only means re-indexing.

**Can I index a network drive or NAS?** Yes. Add it like any other folder. Indexing over the network is slower than a local disk.

**It uses a lot of CPU right after I add a big folder.** That's the first-time analysis of your photos and documents. Switch **CPU usage** to *Eco* or **Pause** indexing from the tray icon; it continues where it left off.

**Can I use it in my browser?** Yes. Right-click the tray icon and choose **Open in browser**.

**Some photos aren't found by description.** They may not be analyzed yet; check the **Indexing** page. Descriptions work best for concrete things like people, objects, places, scenes and text.

---

<sub>Windows Local Search is an independent project and is not affiliated with Microsoft. Third-party components and model licenses are listed in the app under Settings → About.</sub>
