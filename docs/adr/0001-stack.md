# ADR-0001: .NET, PostgreSQL and Elasticsearch

Date: 2026-12-26. Status: accepted.

## Context

The project has to show backend work that matches the junior roles being applied for: C#/.NET, SQL, search, Docker and CI. The data set is about 2.3 million contracts, with text fields that people search in Portuguese.

## Decision

- **C# on .NET 10 (LTS)**: ASP.NET Core minimal APIs for the API, a Worker Service for ingestion and alerts, EF Core for reading in the API. The ingestion writes with Npgsql directly (ADR-0005).
- **PostgreSQL** is the source of truth.
- **Elasticsearch** holds a search index rebuilt from PostgreSQL, with the Portuguese analyser.
- **React, TypeScript and Vite** for the web app.

## Consequences

- Two stores to keep in step. The index is disposable: a full reindex from PostgreSQL must always work, and is tested.
- Elasticsearch needs about 1 GB of memory, which rules out the smallest free hosts.
- PostgreSQL full-text search would have been enough for a first version. Elasticsearch is chosen because it is in the job ads and because of its aggregations, and that reason is written here rather than hidden.
