@echo off
rem Claude Code as the shooter has it, signed in, but with this folder's settings only.
rem The film's window has a home folder of its own; Claude Code needs the real one.
set "USERPROFILE=%RIPRESA_HOME%"
set "HOME=%RIPRESA_HOME%"
set "APPDATA=%RIPRESA_HOME%\AppData\Roaming"
set "LOCALAPPDATA=%RIPRESA_HOME%\AppData\Local"
set "PATH=%RIPRESA_HOME%\.local\bin;%PATH%"
set ANTHROPIC_API_KEY=
set CLAUDECODE=
set CLAUDE_CODE_ENTRYPOINT=
set CLAUDE_CODE_SESSION_ID=
rem No name, mail address or organization on the screen.
set IS_DEMO=1
set CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1
set CLAUDE_CODE_DISABLE_AGENT_VIEW=1
set CLAUDE_CODE_ENABLE_PROMPT_SUGGESTION=false
claude "/clear" --model sonnet --permission-mode default --setting-sources project --strict-mcp-config --mcp-config pwsh-mcp.json --tools "" --allowedTools "mcp__pwsh" --append-system-prompt "The project folder is %CD%. Begin your first pipeline with Set-Location to it, then use relative paths. Print only short summaries, never whole lists of lines. Use one short readable PowerShell pipeline per request, and Update-MatchInFile to change a file. Answer in one or two short plain sentences, without tables or lists."
