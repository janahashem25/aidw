import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// The Api runs on http://localhost:5080. Proxying keeps the sign-in cookie on one origin.
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: { "/api": "http://localhost:5080", "/auth": "http://localhost:5080" },
  },
});
