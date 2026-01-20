# Stonks Bot

A cheap + simple Discord bot for **The Fam** that tracks a small portfolio of tickers, posts a daily summary, and provides a minimal "why <ticker>" research feature (headlines + links only).

Tech:
- C# / .NET 8
- Discord.Net (prefix commands)
- SQLite (Microsoft.Data.Sqlite)
- Serilog
- Docker + Docker Compose

## Discord setup

1. Create an application + bot in the Discord Developer Portal.
2. Enable **Message Content Intent** (required for prefix commands).
3. Invite the bot to your server with minimal permissions:

- View Channels
- Send Messages
- Read Message History
- Create Public Threads
- Send Messages in Threads
- Embed Links

This bot does not require admin.

## Configuration

Copy the example env file:

```bash
cp .env.example .env
```

Required env vars:
- `DISCORD_TOKEN`
- `STONKS_CHANNEL_ID`

Provider choice:
- Default is `finnhub` (`PRICE_PROVIDER=finnhub`, `NEWS_PROVIDER=finnhub`) and requires `FINNHUB_API_KEY`.

Optional env vars:
- `TIMEZONE` (default: `Australia/Brisbane`)
- `DAILY_POST_HOUR` / `DAILY_POST_MINUTE`
- `PREFIX` (default: `!`)
- `DB_PATH` (default in Docker: `/app/data/stonksbot.db`)
- `LOG_LEVEL` (default: `Information`)

## IMPORTANT: do not commit `.env` (even in a private repo)

A private GitHub repo is still not a safe place for long-lived secrets.

Safe workflows:
- **GitHub Actions/Deployments**: store secrets in GitHub Actions Secrets.
- **Server/container**: set environment variables at runtime.
- **Local dev**: keep `.env` only on your machine.

This repo includes `.env` in `.gitignore`.

## Commands

Prefix defaults to `!`.

- `!prediction help`
- `!prediction add <query>`
- `!prediction pick <n>`
- `!prediction remove <ticker>`
- `!prediction list`
- `!prediction show <ticker>`
- `!prediction summary` (manual daily post + thread creation)

Research:
- In the **latest daily thread only**: `why <ticker>` or `!why <ticker>`

## Daily summary behavior

The bot posts daily at `DAILY_POST_HOUR:DAILY_POST_MINUTE` in `TIMEZONE`.

- It posts a message in `STONKS_CHANNEL_ID`.
- It creates a thread under that message named: `Stonks Bot Daily: YYYY-MM-DD`.
- It stores `message_id` and `thread_id` in SQLite (`daily_posts`) so follow-up discussion stays in the same thread.

The scheduler is restart-safe:
- If the bot restarts after the scheduled time, it attempts to post for today (but won’t duplicate if `daily_posts` already contains today).

## Provider limitations (free tier)

This MVP implements **Finnhub**:
- Search: `/search`
- Quote: `/quote`
- News: `/company-news` (last 7 days)

Free tiers are rate-limited.

Mitigations in this repo:
- Basic in-memory caching (quotes ~60s, search ~10m, news ~30m)
- A simple minimum-interval rate limiter (~1 request/sec)

If Finnhub returns no results, the bot will say so (it will not invent reasons).

## Running locally

```bash
dotnet build StonksBot.sln -c Release
dotnet run --project src/StonksBot/StonksBot.csproj
```

SQLite data file:
- On Windows default: `data/stonksbot.db`

## Running with Docker Compose

```bash
docker compose up --build
```

Persistent data:
- `./data` is mounted into the container at `/app/data`.

## Repo structure

- `src/StonksBot/` contains the bot.
- SQLite tables are created automatically on startup.

