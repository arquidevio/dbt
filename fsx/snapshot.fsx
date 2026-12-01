namespace Arquidev.Dbt

#r "paket: nuget Arquidev.Log ~> 0.3.0"

#load "types.fsx"
#load "json.fsx"

open Arquidev.Tools
open System.IO

type private SnapshotProject =
  {
    projectId: string
    kind: string
    fileName: string
    relativePath: string
    relativeDir: string
    dir: string
    dirSlug: string
  }

type private SnapshotRecord =
  {
    changeSetRange: ChangeSetRange option
    changedDirs: Map<string, string list>
    requiredProjects: SnapshotProject list
  }

[<RequireQualifiedAccess>]
module Snapshot =

  let private log = Log.Source "Arquidev.Dbt.Snapshot"

  let private toSnapshotProject (p: ProjectMetadata) : SnapshotProject =
    {
      projectId = p.projectId
      kind = p.kind
      fileName = p.fileName
      relativePath = p.relativePath
      relativeDir = p.relativeDir
      dir = p.dir
      dirSlug = p.dirSlug
    }

  let private toRecord (output: PlanOutput) : SnapshotRecord =
    {
      changeSetRange =
        output.changeSetRange
        |> Option.map (fun r ->
          { r with
              baseCommits = r.baseCommits |> List.sort
          })
      changedDirs =
        output.changedDirs
        |> Option.defaultValue Map.empty
        |> Map.map (fun _ files -> files |> List.sort)
      requiredProjects =
        output.requiredProjects
        |> List.map toSnapshotProject
        |> List.sortBy (fun p -> p.relativePath)
    }

  let private baseName (profile: string) (output: PlanOutput) =
    match output.changeSetRange with
    | Some r ->
      let baseHash = r.baseCommits |> List.head |> (fun h -> h.[0..6])
      let currentHash = r.currentCommit.[0..6]
      $".dbt-{profile}-{baseHash}-{currentHash}"
    | None -> $".dbt-{profile}-all"

  let private filePath (dir: string) (profile: string) (output: PlanOutput) =
    Path.Combine(dir, $"{baseName profile output}.snapshot.json")

  let private missFilePath (dir: string) (profile: string) (output: PlanOutput) =
    Path.Combine(dir, $"{baseName profile output}.snapshot-miss.json")

  let isEnabled () =
    (readEnv<{| DBT_SNAPSHOT: SnapshotMode option |}>()).DBT_SNAPSHOT.IsSome

  let apply (output: PlanOutput) =
    let env =
      readEnv<
        {|
          DBT_SNAPSHOT: SnapshotMode option
          DBT_PROFILE: string option
          DBT_SNAPSHOT_DIR: string option
        |}
       >()

    let profile = env.DBT_PROFILE |> Option.defaultValue "default"
    let dir = env.DBT_SNAPSHOT_DIR |> Option.defaultWith Directory.GetCurrentDirectory

    match env.DBT_SNAPSHOT with
    | None -> ()

    | Some Write ->
      log.header "SNAPSHOT WRITE"
      let snap = toRecord output
      let path = filePath dir profile output
      File.WriteAllText(path, Json.writePretty snap)
      log.info $"Snapshot written to: %s{path}"

    | Some Validate ->
      log.header "SNAPSHOT VALIDATE"
      let path = filePath dir profile output

      if not (File.Exists path) then
        log.error $"Snapshot file not found: %s{path}"
        exit 1

      let saved = File.ReadAllText path |> Json.read<SnapshotRecord>
      let current = toRecord output

      if saved = current then
        log.info "Snapshot matches current output"
      else
        let missPath = missFilePath dir profile output
        File.WriteAllText(missPath, Json.writePretty current)
        log.error $"Snapshot mismatch. Current output written to: %s{missPath}"
        exit 1
