import { describe, it, expect } from "vitest"
import type { DbConn } from "../types"
import {
  buildWherePk,
  deriveConnectionName,
  DEFAULT_PORTS,
  manualPayload,
  portForProviderChange,
  providerLabel,
  isPostgreSql,
  showBrowseFile,
  showDatabaseField,
  showDocumentPermissionOptions,
  showSqlPermissionOptions,
  sqlPermissionFlagsFor,
  sqlQuote,
} from "./connection-helpers"

describe("MongoDb connection form rules", () => {
  const allOn = {
    allowAgentMutations: true,
    allowAgentInsert: true,
    allowAgentUpdate: true,
    allowAgentDelete: true,
    allowAgentDdl: true,
    allowAgentDrop: true,
  }

  it("uses 27017 as the default port and names the connection with it omitted", () => {
    expect(DEFAULT_PORTS.MongoDb).toBe(27017)
    expect(deriveConnectionName("MongoDb", "mongo.internal", "27017", "orders", "")).toBe("orders@mongo.internal")
    expect(deriveConnectionName("MongoDb", "mongo.internal", "27018", "orders", "")).toBe("orders@mongo.internal:27018")
  })

  it("labels the provider MongoDB", () => {
    expect(providerLabel("MongoDb")).toBe("MongoDB")
  })

  it("hides the SQL permission options and the file browser, but keeps the database field", () => {
    expect(showSqlPermissionOptions("MongoDb")).toBe(false)
    expect(showBrowseFile("MongoDb")).toBe(false)
    expect(showDatabaseField("MongoDb")).toBe(true)
  })

  it("keeps the SQL options for the SQL providers", () => {
    expect(showSqlPermissionOptions("MySql")).toBe(true)
    expect(showBrowseFile("Sqlite")).toBe(true)
  })

  it("sends the document permissions and never the create, alter and drop ones", () => {
    expect(showDocumentPermissionOptions("MongoDb")).toBe(true)
    expect(showDocumentPermissionOptions("MySql")).toBe(false)
    expect(sqlPermissionFlagsFor("MongoDb", allOn)).toEqual({
      allowAgentMutations: false,
      allowAgentInsert: true,
      allowAgentUpdate: true,
      allowAgentDelete: true,
      allowAgentDdl: false,
      allowAgentDrop: false,
    })
  })

  it("keeps the database name in the manual payload", () => {
    const mongo = manualPayload("MongoDb", "mongo.internal", "27017", "orders", "reader", "", "")
    expect(mongo.database).toBe("orders")
    expect(mongo.port).toBe(27017)
  })

  it("keeps the port when switching to MongoDb, so other providers' ports are unchanged", () => {
    expect(portForProviderChange("MongoDb", "3306")).toBe("3306")
    expect(portForProviderChange("MongoDb", "")).toBe("")
  })

  it("treats 27017 as another provider's default when switching to RabbitMq", () => {
    expect(portForProviderChange("RabbitMq", "27017")).toBe("15672")
  })
})

describe("deriveConnectionName PostgreSql", () => {
  it("omits the port suffix on 5432", () => {
    expect(deriveConnectionName("PostgreSql", "pg.internal", "5432", "orders", "")).toBe("orders@pg.internal")
  })
  it("appends a non-default port", () => {
    expect(deriveConnectionName("PostgreSql", "pg.internal", "5433", "orders", "")).toBe("orders@pg.internal:5433")
  })
  it("keeps the server-level form without a database", () => {
    expect(deriveConnectionName("PostgreSql", "pg.internal", "5432", "", "")).toBe("pg.internal")
  })
  it("keeps the MySql default port semantics", () => {
    expect(deriveConnectionName("MySql", "mysql.internal", "3306", "orders", "")).toBe("orders@mysql.internal")
    expect(deriveConnectionName("MySql", "mysql.internal", "3307", "orders", "")).toBe("orders@mysql.internal:3307")
  })
  it("uses the Redis default port for the suffix", () => {
    expect(deriveConnectionName("Redis", "redis.internal", "6379", "", "")).toBe("redis.internal")
    expect(deriveConnectionName("Redis", "redis.internal", "6380", "", "")).toBe("redis.internal:6380")
  })
})

describe("providerLabel", () => {
  it("labels PostgreSql as PostgreSQL", () => {
    expect(providerLabel("PostgreSql")).toBe("PostgreSQL")
  })
})

describe("isPostgreSql", () => {
  it("is true for PostgreSql and false for others", () => {
    expect(isPostgreSql({ provider: "PostgreSql" } as DbConn)).toBe(true)
    expect(isPostgreSql({ provider: "MySql" } as DbConn)).toBe(false)
    expect(isPostgreSql({ provider: "Sqlite" } as DbConn)).toBe(false)
    expect(isPostgreSql(null)).toBe(false)
    expect(isPostgreSql(undefined)).toBe(false)
  })
})

describe("SQL literals", () => {
  const mysql = { provider: "MySql" } as DbConn
  const sqlite = { provider: "Sqlite" } as DbConn

  it("keeps a value with a quote and a trailing backslash inside its quotes", () => {
    expect(sqlQuote("o'brien\\", mysql)).toBe("'o''brien\\\\'")
    expect(sqlQuote("o'brien\\", sqlite)).toBe("'o''brien\\'")
  })

  it("quotes text that looks like a number, so MySQL does not match 12abc as well", () => {
    expect(sqlQuote("12", mysql)).toBe("'12'")
    expect(sqlQuote(12, mysql)).toBe("12")
  })

  it("names one row by its quoted key columns", () => {
    expect(buildWherePk(["a", null, 3], ["code", "order", "id"], ["code", "order"], mysql))
      .toBe("`code` = 'a' AND `order` IS NULL")
  })
})
