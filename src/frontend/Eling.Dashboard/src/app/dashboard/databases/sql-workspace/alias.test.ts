import { describe, expect, it } from "vitest";
import { aliasForTable, baseAliasForTable } from "./alias";

describe("aliasForTable", () => {
  it("keeps short later segments whole", () => {
    expect(baseAliasForTable("mst_so")).toBe("mso");
    expect(baseAliasForTable("mst_sio")).toBe("msio");
  });

  it("shortens long later segments", () => {
    expect(baseAliasForTable("mst_price_code")).toBe("mpc");
  });

  it("expands one-character results with consonants", () => {
    expect(baseAliasForTable("driver")).toBe("drvr");
    expect(baseAliasForTable("orders")).toBe("ordr");
  });

  it("keeps two-character results, like mst_route", () => {
    expect(baseAliasForTable("mst_route")).toBe("mr");
    expect(baseAliasForTable("mst_order")).toBe("mo");
  });

  it("avoids a used alias", () => {
    expect(aliasForTable("mst_product_code", ["mpc"])).toBe("mpcd");
  });
});
