import { describe, it, expect } from "vitest"
import {
  manualPayload,
  portForProviderChange,
  showBrowseFile,
  showDatabaseField,
  showSqlPermissionOptions,
  sqlPermissionFlagsFor,
} from "./connection-helpers"

const allOn = {
  allowAgentMutations: true,
  allowAgentInsert: true,
  allowAgentUpdate: true,
  allowAgentDelete: true,
  allowAgentDdl: true,
  allowAgentDrop: true,
}

describe("RabbitMQ connection form rules", () => {
  it("hides the SQL permission options, the database field and the file browser for RabbitMq only", () => {
    expect(showSqlPermissionOptions("RabbitMq")).toBe(false)
    expect(showDatabaseField("RabbitMq")).toBe(false)
    expect(showBrowseFile("RabbitMq")).toBe(false)
    for (const provider of ["MySql", "PostgreSql", "Sqlite", "Redis", "Elasticsearch"]) {
      expect(showSqlPermissionOptions(provider)).toBe(true)
      expect(showBrowseFile(provider) && showDatabaseField(provider) || provider === "Elasticsearch" || provider === "Redis").toBeTruthy()
    }
  })

  it("never carries an SQL permission as true for a RabbitMq request", () => {
    expect(sqlPermissionFlagsFor("RabbitMq", allOn)).toEqual({
      allowAgentMutations: false,
      allowAgentInsert: false,
      allowAgentUpdate: false,
      allowAgentDelete: false,
      allowAgentDdl: false,
      allowAgentDrop: false,
    })
  })

  it("leaves SQL providers' permission flags exactly as they were", () => {
    expect(sqlPermissionFlagsFor("MySql", allOn)).toEqual(allOn)
  })

  it("sends no database name for a RabbitMq connection and keeps it for MySql", () => {
    const rabbit = manualPayload("RabbitMq", "broker.internal", "15672", "orders", "guest", "", "")
    expect(rabbit.database).toBeNull()
    expect(rabbit.host).toBe("broker.internal")

    const mysql = manualPayload("MySql", "db.internal", "3306", "orders", "app", "", "")
    expect(mysql.database).toBe("orders")
  })
})

describe("RabbitMQ default port", () => {
  it("fills the management port when a blank or another provider's default is left in the field", () => {
    expect(portForProviderChange("RabbitMq", "")).toBe("15672")
    expect(portForProviderChange("RabbitMq", "3306")).toBe("15672")
    expect(portForProviderChange("RabbitMq", "5672")).toBe("15672")
  })

  it("keeps a port the person typed for RabbitMQ", () => {
    expect(portForProviderChange("RabbitMq", "15673")).toBe("15673")
  })

  it("leaves other providers' ports alone", () => {
    expect(portForProviderChange("MySql", "15673")).toBe("15673")
    expect(portForProviderChange("MySql", "")).toBe("")
  })
})
