import { describe, expect, it } from "vitest";
import { stripLiterals, withAutoLimit } from "./sql-limit";

describe("stripLiterals", () => {
  it("removes comments and string literals", () => {
    expect(stripLiterals("SELECT 'limit' -- limit\nFROM t /* limit */")).toBe("SELECT ''  \nFROM t  ");
  });
});

describe("withAutoLimit", () => {
  it("appends the chosen limit to a boundless SELECT", () => {
    expect(withAutoLimit("SELECT * FROM users", 500)).toBe("SELECT * FROM users LIMIT 500");
  });

  it("keeps an explicit LIMIT", () => {
    expect(withAutoLimit("SELECT * FROM users LIMIT 25", 100)).toBe("SELECT * FROM users LIMIT 25");
  });

  it("ignores LIMIT inside a literal or comment", () => {
    expect(withAutoLimit("SELECT 'limit' FROM users -- LIMIT 5", 100)).toBe(
      "SELECT 'limit' FROM users -- LIMIT 5 LIMIT 100",
    );
  });

  it("does not touch mutations", () => {
    expect(withAutoLimit("DELETE FROM users", 100)).toBe("DELETE FROM users");
  });
});
