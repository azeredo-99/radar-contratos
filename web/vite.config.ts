/// <reference types="vitest/config" />
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import { cpSync, existsSync } from "node:fs";
import { resolve } from "node:path";
import type { Plugin } from "vite";

function copyDemoData(): Plugin {
  return {
    name: "copy-demo-data",
    apply: "build",
    closeBundle() {
      const from = resolve(import.meta.dirname, "../data/demo");
      if (!existsSync(from)) throw new Error("Run tools/demo/export.py first: data/demo is missing.");
      cpSync(from, resolve(import.meta.dirname, "dist-demo/demo-data"), { recursive: true });
    },
  };
}

// In development the API runs on port 5080 (see README); the dev server forwards /api to it.
const api = process.env.RADAR_API ?? "http://localhost:5080";

// `vite build --mode demo` makes the static demo (docs/demo.md): served under /radar/, with the
// sample from tools/demo/export.py copied in as demo-data/.
export default defineConfig(({ mode }) => ({
  base: mode === "demo" ? "/radar/" : "/",
  build: mode === "demo" ? { outDir: "dist-demo" } : undefined,
  plugins: [react(), ...(mode === "demo" ? [copyDemoData()] : [])],
  server: {
    port: 5173,
    proxy: { "/api": api, "/health": api },
    // ../shared holds the CPV names the alert emails use too.
    fs: { allow: [".", "../shared"] },
  },
  test: {
    environment: "jsdom",
    setupFiles: ["./src/test/setup.ts"],
    css: false,
  },
}));
