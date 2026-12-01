#r "paket: nuget Fake.Tools.Git ~> 6.0
           nuget Arquidev.Log ~> 0.3.0"

namespace Arquidev.Dbt

#load "types.fsx"

open Arquidev.Tools
open Fake.Tools.Git
open System.IO

type BaseCommitStrategy =
  | Override of hash: string
  | Parent
  | MergeBase of targetBranch: string

[<RequireQualifiedAccess>]
module GitDiff =
  let private log = Log.Source "Arquidev.Dbt.GitDiff"
  let pwd = Directory.GetCurrentDirectory()
  let git = CommandHelper.runSimpleGitCommand pwd

  let allDirs (includeRootDir: bool) : Map<string, string list> =
    FileStatus.getAllFiles pwd
    |> Seq.map (fun (_, filePath) ->
      let dir = Path.GetRelativePath(pwd, (FileInfo filePath).Directory.FullName)
      dir, filePath)
    |> fun pairs ->
        if includeRootDir then
          pairs
        else
          pairs |> Seq.filter (fun (dir, _) -> dir <> ".")
    |> Seq.groupBy fst
    |> Seq.map (fun (dir, pairs) -> dir, pairs |> Seq.map snd |> Seq.toList)
    |> Map.ofSeq

  let private diff (includeRootDir: bool) (fromRef: BaseCommitStrategy) (toRef: string option) (worktree: bool) =

    let currentCommit = toRef |> Option.defaultWith (fun () -> git "rev-parse HEAD")
    let baseCommit = fromRef

    if worktree then
      log.info "Worktree mode: diffing the working tree (staged, unstaged, untracked) against the base"
      log.info $"HEAD: %s{currentCommit}"
    else
      log.info $"Current revision: %s{currentCommit}"

    log.info $"Resolving base commit using strategy: %A{fromRef}"

    let baseRefs =
      match baseCommit with
      | Parent
      | Override "0000000000000000000000000000000000000000" when worktree ->
        log.info $"Base revision: HEAD -> {currentCommit}"
        [ currentCommit ]
      | Parent
      | Override "0000000000000000000000000000000000000000" ->
        log.info "Base revisions(s): "
        let output = git $$"""show --no-patch --format="%P" {{currentCommit}}"""
        output.Split ' ' |> Seq.toList
      | Override ref ->
        let resolved = (git $"rev-parse {ref}").Trim()
        log.info $"Base revision override: {ref} -> {resolved}"
        [ resolved ]
      | MergeBase targetBranch ->
        log.info "%s" (git $"fetch origin {targetBranch}:refs/remotes/origin/{targetBranch}")

        let output = git $"""merge-base origin/{targetBranch} {currentCommit} """
        let ref = output.Trim()
        log.info $"Base revision: {ref}"
        [ ref ]

    let changedFiles baseRef =
      if worktree then
        Seq.append
          (FileStatus.getChangedFilesInWorkingCopy pwd baseRef)
          (CommandHelper.getGitResult pwd "ls-files --others --exclude-standard --full-name"
           |> Seq.filter ((<>) "")
           |> Seq.map (fun file -> FileStatus.Added, file))
      else
        FileStatus.getChangedFiles pwd currentCommit baseRef

    let dirs =
      seq {
        for baseRef in baseRefs do
          yield!
            changedFiles baseRef
            |> Seq.map (fun (_, filePath) ->
              let dir = Path.GetRelativePath(pwd, (FileInfo filePath).Directory.FullName)
              dir, filePath)
            |> fun pairs ->
                if includeRootDir then
                  pairs
                else
                  pairs |> Seq.filter (fun (dir, _) -> dir <> ".")
      }
      |> Seq.groupBy fst
      |> Seq.map (fun (dir, pairs) -> dir, pairs |> Seq.map snd |> Seq.distinct |> Seq.toList)
      |> Map.ofSeq

    let info =
      if dirs |> Map.isEmpty then
        "No relevant changes detected"
      else
        "Detected git changes in: "

    log.info $"%s{info}"
    dirs |> Map.iter (fun dir _ -> log.info "%s" dir)

    dirs
    |> Map.iter (fun dir _ ->
      if not (Directory.Exists dir) then
        log.info $"Path '%s{dir}' no longer exists in the repository. Only its dependants will be considered.")

    {
      dirs = dirs
      effectiveRange =
        {
          baseCommits = baseRefs
          currentCommit = currentCommit
        }
    }

  let dirsFromDiff (includeRootDir: bool) (fromRef: BaseCommitStrategy) (toRef: string option) : DiffResult =
    diff includeRootDir fromRef toRef false

  let dirsFromWorktreeDiff (includeRootDir: bool) (fromRef: BaseCommitStrategy) : DiffResult =
    diff includeRootDir fromRef None true
