# NameDayMascot 发布规则（长期有效）

## 版本号

- 下一个版本从 **`v0.1.0.1`** 开始。
- 之后每次发布只递增最后一位：`v0.1.0.1` → `v0.1.0.2` → `v0.1.0.3` ……以此类推。
- 不要擅自跳到 `v0.2.0`、`v1.0.0` 或其他版本段；除非用户明确要求改版本策略。
- 发布时同步更新 `NameDayMascot.csproj` 里的：
  - `<Version>0.1.0.N</Version>`
  - `<AssemblyVersion>0.1.0.N</AssemblyVersion>`
  - `<FileVersion>0.1.0.N</FileVersion>`

## 发布时机（重要）

- **在用户明确说出“发布”之前，不要主动提交/推送新版本，不要打 tag，不要创建 Release。**
- 日常代码修改可以先留在工作区，等用户说“发布”时再统一执行发布流程。
- 用户说“发布”后，按以下顺序执行：
  1. 按规则把版本号改成 `0.1.0.N`；
  2. 本地 `dotnet build -c Release` 和 `dotnet test` 通过；
  3. `git add` + `git commit` + `git push origin main`；
  4. 创建并推送标签 `v0.1.0.N`；
  5. 等待 GitHub Actions 构建并发布 Release，确认资产齐全（Setup.exe、便携 zip、Velopack 更新文件）。

## 安全约束

- 不要 force-push `main`。
- 不要删除或覆盖已经发布的 tag / Release；需要修复时递增最后一位重新发布。
- 发布前必须确认工作区没有遗漏的未提交修改。
