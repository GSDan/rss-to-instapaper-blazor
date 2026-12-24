# Contributing to RSS to Instapaper

Thank you for your interest in contributing to **RSS to Instapaper**!

## Development Guidelines

This project follows a **Spec-Driven Development (SDD)** workflow:

1. Review the specifications under [`specs/`](specs/) before changing models, endpoints, UI components, or extension seams.
2. Update the relevant spec(s) alongside your code changes when introducing or altering behaviour.
3. Run the build and test suite and ensure everything passes with zero warnings:
   ```bash
   dotnet build --nologo -v quiet
   dotnet test --nologo -v quiet
   ```
4. Follow the architectural rules in [`README.md`](README.md) and [`specs/01-architecture-srs.md`](specs/01-architecture-srs.md) (BFF cookie auth, strict `/api/*` anti-forgery, deny-by-default authorization, and strict per-user feed isolation).

## Contributor License Agreement (CLA)

RSS to Instapaper is released under the **GNU Affero General Public License v3.0 or later (`AGPL-3.0-or-later`)** and copyright is held by **User-First Solutions**.

To keep licensing clear and flexible for the project maintainer, all non-trivial contributions (pull requests) require a **Contributor License Agreement (CLA)** granting **User-First Solutions** a perpetual, worldwide, non-exclusive, royalty-free, irrevocable license to use, modify, distribute, and relicense your contribution alongside the project—while you retain copyright to your own work.

- Before opening a pull request for a non-trivial change, please confirm in the PR description that you own the rights to your contribution and agree to these terms (or complete the repository's CLA check once prompted).
- Please open an issue first for major feature proposals or architectural changes so we can align on the spec before implementation.
