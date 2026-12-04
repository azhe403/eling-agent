import { describe, expect, it } from "vitest"

import { DEFAULT_JOB_ORDER, DEFAULT_JOB_SORT, jobSortQuery, workspaceName } from "./job-sorting"

describe("jobSortQuery", () => {
  it("is empty for the default pair, Name A to Z", () => {
    expect([DEFAULT_JOB_SORT, DEFAULT_JOB_ORDER]).toEqual(["name", "asc"])
    expect(jobSortQuery("name", "asc")).toBe("")
  })

  it("names the pair otherwise, with `order` and never `dir`", () => {
    expect(jobSortQuery("name", "desc")).toBe("?sort=name&order=desc")
    expect(jobSortQuery("started", "asc")).toBe("?sort=started&order=asc")
  })
})

describe("workspaceName", () => {
  it("takes the last segment of Windows and POSIX paths", () => {
    expect(workspaceName("C:\\code\\alpha-app\\")).toBe("alpha-app")
    expect(workspaceName("/srv/beta-api")).toBe("beta-api")
    expect(workspaceName(".")).toBe("")
    expect(workspaceName("")).toBe("")
  })
})
