import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { RouterProvider } from "react-router/dom";
import { createBrowserRouter, createHashRouter } from "react-router";
import { isDemo } from "./api";
import "@fontsource/ibm-plex-sans/400.css";
import "@fontsource/ibm-plex-sans/500.css";
import "@fontsource/ibm-plex-sans/600.css";
import "@fontsource/source-serif-4/600.css";
import "@fontsource/source-serif-4/700.css";
import "./styles.css";
import { routes } from "./routes";

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    {/* The demo is static files under a folder, with no server to answer every path. */}
    <RouterProvider router={isDemo ? createHashRouter(routes) : createBrowserRouter(routes)} />
  </StrictMode>,
);
