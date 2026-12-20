#!/usr/bin/env python3
"""Unit tests for scripts/check_openapi.py."""

from __future__ import annotations

import copy
import json
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPTS_DIR = Path(__file__).resolve().parent
sys.path.insert(0, str(SCRIPTS_DIR))
import check_openapi  # noqa: E402


def sample_doc() -> dict:
    return {
        "openapi": "3.2.0",
        "info": {
            "title": "PatientBooking API",
            "version": "v1",
            "description": "Booking API.",
        },
        "paths": {
            "/api/Clinic": {
                "get": {
                    "operationId": "ListClinics",
                    "summary": "Lists clinics.",
                    "description": "Returns all active clinics.",
                    "responses": {
                        "200": {
                            "description": "OK",
                            "content": {
                                "application/json": {
                                    "schema": {
                                        "type": "array",
                                        "items": {"$ref": "#/components/schemas/GetClinicDto"},
                                    }
                                }
                            },
                        }
                    },
                },
                "post": {
                    "operationId": "CreateClinic",
                    "summary": "Creates a clinic.",
                    "description": "Creates a clinic (Admin only).",
                    "security": [{"Bearer": []}],
                    "requestBody": {
                        "description": "Clinic details.",
                        "required": True,
                        "content": {
                            "application/json": {
                                "schema": {"$ref": "#/components/schemas/CreateClinicDto"}
                            }
                        },
                    },
                    "responses": {
                        "200": {
                            "description": "OK",
                            "content": {
                                "application/json": {
                                    "schema": {"$ref": "#/components/schemas/GetClinicDto"}
                                }
                            },
                        }
                    },
                },
            },
            "/api/Clinic/{id}": {
                "get": {
                    "operationId": "GetClinic",
                    "summary": "Gets a clinic.",
                    "description": "Returns one clinic by id.",
                    "parameters": [
                        {
                            "name": "id",
                            "in": "path",
                            "required": True,
                            "description": "Clinic identifier.",
                            "schema": {"type": "integer", "format": "int32"},
                        }
                    ],
                    "responses": {
                        "200": {
                            "description": "OK",
                            "content": {
                                "application/json": {
                                    "schema": {"$ref": "#/components/schemas/GetClinicDto"}
                                }
                            },
                        }
                    },
                }
            },
        },
        "components": {
            "securitySchemes": {
                "Bearer": {"type": "http", "scheme": "bearer", "bearerFormat": "JWT"}
            },
            "schemas": {
                "CreateClinicDto": {
                    "type": "object",
                    "description": "Clinic creation payload.",
                    "required": ["name"],
                    "properties": {
                        "name": {"type": "string", "description": "Unique clinic name."}
                    },
                },
                "GetClinicDto": {
                    "type": "object",
                    "description": "Clinic representation.",
                    "required": ["id", "name"],
                    "properties": {
                        "id": {"type": "integer", "format": "int32", "description": "Clinic id."},
                        "name": {"type": "string", "description": "Clinic name."},
                    },
                },
                "LineItemType": {
                    "enum": ["None", "Standard", "FirstTime"],
                    "description": "Line item category.",
                },
            },
        },
    }


class OpenApiCheckerTests(unittest.TestCase):
    def test_valid_spec_passes_descriptions_and_identical_diff(self) -> None:
        doc = sample_doc()
        errors, ops, schemas = check_openapi.check_structure_and_descriptions(doc)
        self.assertEqual(errors, [])
        self.assertEqual(ops, 3)
        self.assertEqual(schemas, 3)
        self.assertEqual(check_openapi.diff_breaking_changes(doc, copy.deepcopy(doc)), [])

    def test_missing_operation_param_and_schema_descriptions_fail(self) -> None:
        doc = sample_doc()
        del doc["paths"]["/api/Clinic"]["get"]["description"]
        doc["paths"]["/api/Clinic/{id}"]["get"]["parameters"][0]["description"] = "   "
        del doc["components"]["schemas"]["GetClinicDto"]["properties"]["name"]["description"]
        del doc["components"]["schemas"]["LineItemType"]["description"]

        errors, _, _ = check_openapi.check_structure_and_descriptions(doc)
        self.assertIn("missing-description: GET /api/Clinic missing description", errors)
        self.assertIn("missing-description: GET /api/Clinic/{id} param path:id", errors)
        self.assertIn("missing-description: schema GetClinicDto.name", errors)
        self.assertIn("missing-description: schema LineItemType", errors)

    def test_additive_non_breaking_changes_pass_diff(self) -> None:
        base = sample_doc()
        curr = copy.deepcopy(base)
        curr["paths"]["/api/Clinic"]["get"]["parameters"] = [
            {
                "name": "search",
                "in": "query",
                "required": False,
                "description": "Optional name filter.",
                "schema": {"type": "string"},
            }
        ]
        curr["components"]["schemas"]["GetClinicDto"]["properties"]["phone"] = {
            "type": "string",
            "description": "Optional clinic phone number.",
        }
        curr["components"]["schemas"]["LineItemType"]["enum"].append("FollowUp")

        self.assertEqual(check_openapi.diff_breaking_changes(base, curr), [])

    def test_breaking_changes_are_detected_deterministically(self) -> None:
        base = sample_doc()
        curr = copy.deepcopy(base)
        del curr["paths"]["/api/Clinic/{id}"]
        curr["paths"]["/api/Clinic"]["get"]["security"] = [{"Bearer": []}]
        del curr["components"]["schemas"]["GetClinicDto"]["properties"]["name"]
        curr["components"]["schemas"]["CreateClinicDto"]["required"].append("address")
        curr["components"]["schemas"]["LineItemType"]["enum"].remove("FirstTime")

        ids = [fid for fid, _ in check_openapi.diff_breaking_changes(base, curr)]
        self.assertIn("removed-operation:GET /api/Clinic/{id}", ids)
        self.assertIn("added-security-requirement:GET /api/Clinic", ids)
        self.assertIn("removed-schema-property:GetClinicDto.name", ids)
        self.assertIn("added-required-property:CreateClinicDto.address", ids)
        self.assertIn("removed-enum-value:LineItemType:FirstTime", ids)

    def test_cli_blocks_unapproved_breaking_diff_and_allows_approved_diff(self) -> None:
        base = sample_doc()
        curr = copy.deepcopy(base)
        del curr["components"]["schemas"]["GetClinicDto"]["properties"]["name"]

        with tempfile.TemporaryDirectory() as tmp:
            tmp_dir = Path(tmp)
            base_path = tmp_dir / "base.json"
            curr_path = tmp_dir / "curr.json"
            approved_path = tmp_dir / "approved.json"

            base_path.write_text(json.dumps(base, indent=2) + "\n", encoding="utf-8", newline="\n")
            curr_path.write_text(json.dumps(curr, indent=2) + "\n", encoding="utf-8", newline="\n")
            approved_path.write_text(
                json.dumps({"schema_version": 1, "approved": []}, indent=2) + "\n",
                encoding="utf-8",
                newline="\n",
            )

            rc_fail = check_openapi.main(
                [
                    "--spec",
                    str(curr_path),
                    "--baseline",
                    str(base_path),
                    "--approved",
                    str(approved_path),
                ]
            )
            self.assertEqual(rc_fail, 1)

            approved_path.write_text(
                json.dumps(
                    {
                        "schema_version": 1,
                        "approved": [
                            {
                                "id": "removed-schema-property:GetClinicDto.name",
                                "reason": "Intentional test approval.",
                                "approved_by": "test",
                                "approved_at": "2026-12-20T00:00:00Z",
                            }
                        ],
                    },
                    indent=2,
                )
                + "\n",
                encoding="utf-8",
                newline="\n",
            )
            rc_pass = check_openapi.main(
                [
                    "--spec",
                    str(curr_path),
                    "--baseline",
                    str(base_path),
                    "--approved",
                    str(approved_path),
                ]
            )
            self.assertEqual(rc_pass, 0)

    def test_cli_rejects_crlf_line_endings(self) -> None:
        doc = sample_doc()
        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp) / "v1.json"
            p.write_bytes((json.dumps(doc, indent=2) + "\n").replace("\n", "\r\n").encode("utf-8"))
            rc = check_openapi.main(["--spec", str(p), "--approved", str(Path(tmp) / "missing.json")])
            self.assertEqual(rc, 1)


if __name__ == "__main__":
    unittest.main()
