# Stroma — тренировочный дневник для Android (.NET MAUI Blazor Hybrid)

Автономное (100% offline-first) мобильное приложение для планирования, выполнения и анализа тренировок на **.NET 11 MAUI Blazor Hybrid** и **SQLite**.

## Структура решения

- `Stroma.Core` — доменные модели, детерминированные алгоритмы прогрессии, `CycleEngine` (счётчик циклов, сквозные веса по циклу, чередование упражнений по циклам), 4-недельная адаптация, расширенный каталог упражнений, аналитика (1ПМ, скользящее среднее веса за 7 дней, недельный объём, прямые/косвенные подходы по мышцам, WHtR, темп плавания, рекомендации по калорийности), OpenXML-экспорт в `.xlsx`, кодеки для настройки программ и анализа в ChatGPT, а также `SqliteSportRepository`.
- `Stroma.App` — приложение .NET MAUI Blazor Hybrid (`net11.0-android` и `net11.0-windows10.0.19041.0`) с модульным UI, нативным Android Foreground Service для фонового таймера отдыха и Android Share Sheet.
- `Stroma.Tests` — модульные и интеграционные SQLite-тесты (`xUnit`).
- `concept-a.html`, `concept-b.html` — исходные HTML-макеты интерфейса.

## Сборка и тесты

```powershell
dotnet test Stroma.Tests/Stroma.Tests.csproj -c Release
dotnet publish Stroma.App/Stroma.App.csproj -f net11.0-android -c Release -p:AndroidPackageFormat=apk
```
