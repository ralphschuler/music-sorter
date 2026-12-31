import { supported, separate, scan, plan, newRun, copy } from "./engine.js";

const $ = (s) => document.querySelector(s);
if (supported(window)) {
  $("#unsupported").hidden = true;
  $("main").hidden = false;
  setupKey();
  start();
}

function start() {
  let inputs = [],
    output,
    tracks = [],
    rows = [];
  const pattern = $("#pattern"),
    profiles = $("#profiles");
  const report = (message) => ($("output").textContent = message);
  const initial = "{artist}/{album}/{title}";
  pattern.value = initial;
  const prefix = "music-sorter:template:";
  try {
    for (const key of Object.keys(localStorage))
      if (key.startsWith(prefix))
        profiles.add(new Option(key.slice(prefix.length), key));
  } catch {
    report("Storage unavailable. Profiles cannot be saved.");
  }

  function preview() {
    rows = [];
    $("#sort").disabled = true;
    $("tbody").replaceChildren();
    try {
      rows = plan(tracks, pattern.value);
      for (const item of rows) {
        const row = $("tbody").insertRow();
        row.title = item.hash;
        for (const text of [
          item.source,
          item.status + " " + item.warning,
          item.path || "—",
        ])
          row.insertCell().textContent = text;
      }
      $("#sort").disabled = !output || !rows.length;
      report(
        tracks.length +
          " tracks · " +
          rows.filter((r) => r.path).length +
          " to copy",
      );
    } catch (e) {
      report(e.message);
    }
  }
  function reset() {
    tracks = [];
    $("#folders").textContent =
      "Inputs: " +
      (inputs.map((h) => h.name).join(", ") || "—") +
      " → Output: " +
      (output?.name || "—");
    preview();
  }
  reset();
  pattern.oninput = preview;
  profiles.onchange = () => {
    pattern.value = profiles.value
      ? localStorage.getItem(profiles.value) || initial
      : initial;
    preview();
  };
  function action(selector, run) {
    $(selector).onclick = async () => {
      const controls = [...document.querySelectorAll("button,input,select")];
      controls.forEach((c) => (c.disabled = true));
      try {
        await run();
      } catch (e) {
        report(e.name === "AbortError" ? "Cancelled" : e.message);
      } finally {
        controls.forEach((c) => (c.disabled = false));
        $("#sort").disabled = !output || !rows.length;
      }
    };
  }
  action("#save", () => {
    plan([], pattern.value);
    const name = prompt("Profile name (stored in this browser)")?.trim();
    if (!name) return;
    const key = prefix + name;
    if (localStorage.getItem(key) !== null) throw Error("Choose a new name.");
    localStorage.setItem(key, pattern.value);
    profiles.add(new Option(name, key));
    profiles.value = key;
  });
  action("#clear", () => {
    inputs = [];
    output = undefined;
    reset();
  });
  action("#add", async () => {
    const input = await window.showDirectoryPicker({ mode: "read" });
    for (const other of [...inputs, output])
      if (other) await separate(input, other);
    inputs.push(input);
    reset();
  });
  action("#out", async () => {
    const dest = await window.showDirectoryPicker({ mode: "readwrite" });
    for (const input of inputs) await separate(input, dest);
    output = dest;
    reset();
  });
  action("#scan", async () => {
    reset();
    if (!inputs.length) throw Error("Add an input folder first.");
    const found = [];
    for (const dir of inputs) await scan(dir, found, report);
    tracks = found.sort((a, b) => a.source.localeCompare(b.source));
    preview();
  });
  action("#sort", async () => {
    if ((await output.requestPermission({ mode: "readwrite" })) !== "granted")
      throw Error("Write permission required.");
    const root = await newRun(output);
    let count = 0;
    try {
      for (const item of rows)
        if (item.path) {
          report("Copying " + item.source);
          await copy(root, item);
          count++;
        }
      report(count + " verified copies in " + root.name);
    } catch (e) {
      report(
        "Stopped after " +
          count +
          " verified copies. Check partial export in " +
          root.name +
          ". " +
          e.message,
      );
    }
  });
}

function setupKey() {
  const name = "music-sorter:acoustid:application-key";
  const field = $("#api-key");
  const status = $("#key-status");
  const save = $("#save-key");

  function update(operation) {
    try {
      if (operation === "save") {
        const value = field.value.trim();
        if (!value) {
          status.textContent = "Enter a key to save.";
          return;
        }
        localStorage.setItem(name, value);
      } else if (operation === "delete") {
        localStorage.removeItem(name);
      }
      const saved = localStorage.getItem(name) !== null;
      save.textContent = saved ? "Replace key" : "Save key";
      status.textContent = saved ? "Key saved in this browser." : "No key saved.";
    } catch {
      status.textContent = "Cannot access local storage. Check browser settings.";
    } finally {
      field.value = "";
    }
  }

  save.onclick = () => update("save");
  $("#delete-key").onclick = () => update("delete");
  window.addEventListener("storage", (event) => {
    if (event.key === name || event.key === null) update();
  });
  update();
}
