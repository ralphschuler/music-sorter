import { parseBlob } from "music-metadata";
import { sha256 } from "@noble/hashes/sha2.js";
import { bytesToHex } from "@noble/hashes/utils.js";

export function supported(win) {
  const nav = win.navigator;
  const data = nav.userAgentData;
  return (
    win.location.protocol === "https:" &&
    win.isSecureContext &&
    typeof win.showDirectoryPicker === "function" &&
    !nav.brave &&
    data?.mobile === false &&
    ["Windows", "Linux", "macOS", "Chrome OS"].includes(data.platform) &&
    data.brands.some((b) =>
      ["Google Chrome", "Microsoft Edge"].includes(b.brand),
    ) &&
    !/Android|Mobile|OPR\/|Vivaldi|SamsungBrowser/i.test(nav.userAgent)
  );
}

export async function separate(a, b) {
  if ((await a.isSameEntry(b)) || (await a.resolve(b)) || (await b.resolve(a)))
    throw Error("Choose separate folders. Folders cannot overlap.");
}

async function digest(file) {
  const hash = sha256.create();
  for await (const chunk of file.stream()) hash.update(chunk);
  return bytesToHex(hash.digest());
}

export async function scan(dir, tracks, report, path = dir.name) {
  for await (const handle of dir.values()) {
    const source = path + "/" + handle.name;
    if (handle.kind === "directory") {
      await scan(handle, tracks, report, source);
      continue;
    }
    const ext = handle.name.match(
      /\.(mp3|flac|m4[ab]|aac|wav|aiff?|ogg|oga|opus|wma|ape|wv|mpc|alac)$/i,
    )?.[0];
    if (!ext) continue;
    report(source);
    const file = await handle.getFile();
    const hash = await digest(file);
    const tags = Object.create(null);
    tags.filename = handle.name.slice(0, -ext.length);
    tags.extension = ext.slice(1);
    let warning = "";
    try {
      const { common, native } = await parseBlob(file, { skipCovers: true });
      for (const key of [
        "artist",
        "title",
        "genre",
        "album",
        "year",
        "bpm",
        "isrc",
      ]) {
        const value = common[key];
        tags[key] = Array.isArray(value)
          ? value.join(" + ")
          : String(value ?? "").trim();
      }
      tags.artistinitial = [...tags.artist][0]?.toUpperCase();
      const frames = new Map();
      for (const [format, entries] of Object.entries(native)) {
        if (!format.startsWith("ID3v2")) continue;
        for (const { id, value } of entries) {
          const text = typeof value === "string" ? value : value?.text;
          if (typeof text !== "string") continue;
          const key = "id3:" + id.toLowerCase();
          if (!frames.has(key)) frames.set(key, new Set());
          frames.get(key).add(text);
        }
      }
      for (const [key, set] of frames) tags[key] = [...set].join(" + ");
    } catch {
      warning = "Tags unreadable";
    }
    tracks.push({ handle, source, hash, tags, ext, warning });
  }
}

function safe(value) {
  let name = value
    .normalize("NFKC")
    .replace(/[\p{Cc}<>:"/\\|?*]/gu, "_")
    .trim();
  let length = 0;
  const encoder = new TextEncoder();
  name = [...name]
    .filter((c) => (length += encoder.encode(c).length) <= 175)
    .join("")
    .replace(/[. ]+$/, "");
  if (
    /^(con|prn|aux|nul|conin\$|conout\$|com[1-9]|lpt[1-9]) *(\.|$)/i.test(name)
  )
    name = "_" + name;
  return name || "Unknown";
}

const normalize = (s) =>
  s.normalize("NFKC").trim().replace(/\s+/g, " ").toUpperCase();
export function plan(tracks, template) {
  const parts = template.split(/[/\\]/);
  if (
    parts.some(
      (p) =>
        !p.trim() ||
        /^\.+$/.test(p.trim()) ||
        /[{}]/.test(
          p.replace(
            /\{(artist|artistinitial|title|album|genre|year|bpm|isrc|filename|extension|id3:[^{}]+)\}/gi,
            "",
          ),
        ),
    )
  )
    throw Error(
      "Check the template for empty folders, dots or unknown fields.",
    );
  const groups = new Map(),
    seen = new Set(),
    paths = new Set();
  const keys = tracks.map(({ tags, hash }) => {
    if (!tags.artist || !tags.title) return;
    const key = JSON.stringify([normalize(tags.artist), normalize(tags.title)]);
    if (!groups.has(key)) groups.set(key, new Set());
    groups.get(key).add(hash);
    return key;
  });
  return tracks.map((track, i) => {
    const { tags, hash, ext } = track;
    if (seen.has(hash)) return { ...track, status: "Duplicate" };
    seen.add(hash);
    const variant = groups.get(keys[i])?.size > 1;
    const folders = parts.map((p) =>
      safe(
        p.replace(
          /\{([^{}]+)\}/g,
          (_, k) => tags[k.toLowerCase()] || "Unknown",
        ),
      ),
    );
    let stem = folders.pop();
    if (stem.toLowerCase().endsWith(ext.toLowerCase()))
      stem = safe(stem.slice(0, -ext.length));
    const suffix = "~" + hash.slice(0, 12);
    let path = [...folders, stem + (variant ? suffix : "") + ext].join("/");
    for (let n = 1; paths.has(normalize(path)); n++)
      path = [...folders, stem + suffix + (n === 1 ? "" : "~" + n) + ext].join(
        "/",
      );
    paths.add(normalize(path));
    return { ...track, path, status: variant ? "Variant" : "Ready" };
  });
}

// Only write inside a fresh, unpredictable per-run directory.
async function absent(dir, name) {
  for await (const entry of dir.keys())
    if (normalize(entry) === normalize(name))
      throw Error("Destination exists: " + name);
}

export async function copy(root, item) {
  const file = await item.handle.getFile();
  if ((await digest(file)) !== item.hash)
    throw Error("Source changed. Scan again.");
  const parts = item.path.split("/");
  const name = parts.pop();
  let dir = root;
  for (const part of parts)
    dir = await dir.getDirectoryHandle(part, { create: true });
  await absent(dir, name);
  const dest = await dir.getFileHandle(name, { create: true });
  if ((await dest.getFile()).size) throw Error("Destination changed.");
  await file.stream().pipeTo(await dest.createWritable({ mode: "exclusive" }));
  if ((await digest(await dest.getFile())) !== item.hash)
    throw Error("Copy verification failed.");
}

export async function newRun(output) {
  const name = "Music Sorter " + crypto.randomUUID();
  await absent(output, name);
  return output.getDirectoryHandle(name, { create: true });
}
