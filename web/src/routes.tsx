import type { RouteObject } from "react-router";
import { Layout } from "./components/Layout";
import { AboutPage, NotFoundPage } from "./pages/AboutPage";
import { AlertConfirmPage, AlertManagePage } from "./pages/AlertPages";
import { ContractPage } from "./pages/ContractPage";
import { EntitiesPage } from "./pages/EntitiesPage";
import { EntityPage } from "./pages/EntityPage";
import { QualityPage } from "./pages/QualityPage";
import { SearchPage } from "./pages/SearchPage";
import { SignalPage, SignalsPage } from "./pages/SignalPages";

export const routes: RouteObject[] = [
  {
    element: <Layout />,
    children: [
      { index: true, element: <SearchPage /> },
      { path: "contratos/:id", element: <ContractPage /> },
      { path: "entidades", element: <EntitiesPage /> },
      { path: "entidades/:id", element: <EntityPage /> },
      { path: "sinais", element: <SignalsPage /> },
      { path: "sinais/:slug", element: <SignalPage /> },
      { path: "qualidade", element: <QualityPage /> },
      { path: "sobre", element: <AboutPage /> },
      { path: "alertas/confirmar", element: <AlertConfirmPage /> },
      { path: "alertas/gerir", element: <AlertManagePage /> },
      { path: "*", element: <NotFoundPage /> },
    ],
  },
];
