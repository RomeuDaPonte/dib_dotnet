# Renamed tests (2026-12-14)

The tests no longer compare the new app with the legacy app (PLAN.md §11, items 2 and 7): the golden files in
`tests/fixtures/golden` are the new app's own expected results. Test names that said the new app behaves "like the
legacy code", gives "the legacy text", follows "the legacy order", and so on, were renamed to say what is expected
instead ("as the golden file expects", "the expected text", "in order"). A test checks the same thing as before;
only its name changed.

Names that still say "legacy" are about data the new app must keep reading, which stays legacy: backups made by the
legacy app (`LegacyBackupImportTests`, `A_backup_made_by_the_legacy_app_restores_unchanged`), the documents and BSON
types it stored (`LegacyModelMappingTests`, `LegacyModelMongoTests`, `Writes_the_bson_type_the_legacy_driver_writes`),
its password hashes and tokens (`The_seeded_legacy_admin_hash_verifies`,
`Reads_the_claims_of_a_token_made_by_the_legacy_library`), the `LegacyEmail` rule and the legacy defects of
ADR-0005 (`D1_the_legacy_state_route_never_finds_the_job` checks what the golden file records about D1).

Classes and files renamed:

| Before | After |
|---|---|
| `LegacyRunReplayTests` | `RecordedRunReplayTests` |
| `LegacySavesTests` | `SettingsSavesTests` |
| `LegacyHttp` | `ContractHttp` |

Test methods renamed (search for the old name here to find the new one):

| Before | After |
|---|---|
| `Unknown_email_is_the_legacy_400_text_and_never_checks_a_password` | `Unknown_email_is_the_400_text_and_never_checks_a_password` |
| `Wrong_password_is_the_legacy_400_text` | `Wrong_password_is_the_400_text` |
| `Email_match_is_exact_like_the_legacy_findOne` | `Email_match_is_exact` |
| `A_user_without_a_password_hash_fails_like_bcrypt_compare_in_the_legacy_app` | `A_user_without_a_password_hash_fails_like_bcrypt_compare` |
| `Gives_the_legacy_message` | `Gives_the_expected_message` |
| `Create_checks_the_email_before_the_model_and_hashes_with_the_legacy_format` | `Create_checks_the_email_before_the_model_and_hashes_with_bcryptjs` |
| `A_delete_that_deletes_nothing_is_the_legacy_500` | `A_delete_that_deletes_nothing_is_a_500` |
| `Get_answers_not_found_and_casts_like_legacy` | `Get_answers_not_found_and_casts_the_id` |
| `Patch_bodies_are_validated_and_cast_like_the_legacy_route` | `Patch_bodies_are_validated_and_cast_as_the_golden_file_expects` |
| `Task_bodies_and_ids_are_validated_like_the_legacy_route` | `Task_bodies_and_ids_are_validated_as_the_golden_file_expects` |
| `Import_bodies_are_validated_like_the_legacy_route` | `Import_bodies_are_validated_as_the_golden_file_expects` |
| `Create_and_clone_bodies_are_validated_like_the_legacy_code` | `Create_and_clone_bodies_are_validated_as_the_golden_file_expects` |
| `Edits_are_validated_with_the_schema_legacy_meant_to_apply` | `Edits_are_validated_with_the_intended_edit_schema` |
| `Search_queries_are_validated_like_the_legacy_code` | `Search_queries_are_validated_as_the_golden_file_expects` |
| `Numbers_are_the_legacy_ones` | `Numbers_are_the_expected_ones` |
| `A_budget_with_a_job_or_already_downloaded_still_gets_its_PDF_as_legacy` | `A_budget_with_a_job_or_already_downloaded_still_gets_its_PDF` |
| `What_legacy_fails_on_is_a_500_and_nothing_is_saved` | `Unusable_data_is_a_500_and_nothing_is_saved` |
| `A_client_without_a_payment_condition_is_refused_like_the_legacy_save` | `A_client_without_a_payment_condition_is_refused` |
| `A_missing_folder_is_the_legacy_500_and_the_budget_keeps_its_default_task_d6` | `A_missing_folder_is_a_500_and_the_budget_keeps_its_default_task_d6` |
| `Gives_the_legacy_answer` | `Gives_the_expected_answer` |
| `Get_casts_the_id_and_answers_the_legacy_400` | `Get_casts_the_id_and_answers_400` |
| `Search_refusals_are_the_legacy_500_with_the_reason_in_the_log` | `Search_refusals_are_a_500_with_the_reason_in_the_log` |
| `Search_sends_the_five_patterns_in_the_legacy_order` | `Search_sends_the_five_patterns_in_order` |
| `Create_validates_casts_and_stores_like_the_legacy_code` | `Create_validates_casts_and_stores_as_the_golden_file_expects` |
| `Edit_validates_and_refuses_like_the_legacy_code` | `Edit_validates_and_refuses_as_the_golden_file_expects` |
| `Search_builds_the_legacy_patterns` | `Search_builds_the_expected_patterns` |
| `Types_are_the_legacy_getAllEntityTypes` | `Types_are_the_expected_entity_types` |
| `Joi_refuses_with_the_legacy_text` | `Joi_refuses_with_the_expected_text` |
| `A_new_dates_document_gets_the_end_dates_in_the_legacy_order` | `A_new_dates_document_gets_the_end_dates_in_the_expected_order` |
| `The_year_is_the_range_the_legacy_code_with_D10_fixed_sends` | `The_year_is_its_whole_Lisbon_calendar_year_D10` |
| `A_year_legacy_reads_as_an_Invalid_Date_has_no_range` | `A_year_that_is_an_Invalid_Date_has_no_range` |
| `An_invalid_year_is_the_legacy_500_with_the_cast_error_logged_and_nothing_counted` | `An_invalid_year_is_a_500_with_the_cast_error_logged_and_nothing_counted` |
| `Registering_hours_without_the_statistic_is_the_legacy_type_error` | `Registering_hours_without_the_statistic_is_a_type_error` |
| `A_single_property_is_refused_where_the_legacy_save_fails` | `A_single_property_is_refused_where_the_save_fails` |
| `Bodies_are_validated_and_cast_like_the_legacy_code` | `Bodies_are_validated_and_cast_as_the_golden_file_expects` |
| `Label_payloads_are_the_legacy_ones_in_the_companys_zone` | `Label_payloads_are_the_expected_ones_in_the_companys_zone` |
| `Budgeted_hours_are_the_legacy_sums_per_type` | `Budgeted_hours_are_the_sums_per_type` |
| `The_checks_come_in_the_legacy_order_and_write_nothing` | `The_checks_come_in_the_expected_order_and_write_nothing` |
| `The_checks_come_in_the_legacy_order` | `The_checks_come_in_the_expected_order` |
| `A_template_without_printers_is_the_legacy_400_after_the_labels_before_it` | `A_template_without_printers_is_a_400_after_the_labels_before_it` |
| `What_legacy_throws_on_before_the_first_label_is_the_500_with_nothing_sent` | `A_failure_before_the_first_label_is_a_500_with_nothing_sent` |
| `The_counters_are_one_read_of_the_legacy_seven_counts` | `The_counters_are_one_read_of_the_seven_counts` |
| `A_budget_the_legacy_save_refuses_is_a_500_with_nothing_written` | `A_budget_the_save_refuses_is_a_500_with_nothing_written` |
| `D26_a_value_the_legacy_save_refuses_writes_nothing` | `D26_a_value_the_save_refuses_writes_nothing` |
| `Create_marks_the_budget_saves_the_job_moves_the_folders_and_prints_in_the_legacy_order` | `Create_marks_the_budget_saves_the_job_moves_the_folders_and_prints_in_that_order` |
| `A_failed_move_is_the_legacy_500_after_the_job_is_saved_and_nothing_is_printed` | `A_failed_move_is_a_500_after_the_job_is_saved_and_nothing_is_printed` |
| `Create_user_answers_like_the_legacy_code` | `Create_user_answers_as_the_golden_file_expects` |
| `Edit_user_validates_and_refuses_like_the_legacy_code` | `Edit_user_validates_and_refuses_as_the_golden_file_expects` |
| `Prices_validate_and_convert_like_the_legacy_code` | `Prices_validate_and_convert_as_the_golden_file_expects` |
| `Printer_settings_validate_like_the_legacy_code` | `Printer_settings_validate_as_the_golden_file_expects` |
| `Printer_ids_are_checked_before_the_body_like_the_legacy_code` | `Printer_ids_are_checked_before_the_body` |
| `Payment_methods_validate_like_the_legacy_code` | `Payment_methods_validate_as_the_golden_file_expects` |
| `The_ip_pattern_is_the_one_of_the_legacy_joi` | `The_ip_pattern_is_the_one_of_joi` |
| `Roles_are_the_legacy_getAllRoles` | `Roles_are_the_expected_list` |
| `Prices_update_without_a_prices_document_is_the_legacy_500` | `Prices_update_without_a_prices_document_is_a_500` |
| `Payment_methods_check_the_name_and_the_id_like_legacy` | `Payment_methods_check_the_name_and_the_id` |
| `Seeding_creates_the_legacy_defaults_only_when_missing` | `Seeding_creates_the_defaults_only_when_missing` |
| `An_answer_that_is_neither_a_success_nor_4xx_shows_the_legacy_notification` | `An_answer_that_is_neither_a_success_nor_4xx_shows_the_error_notification` |
| `IsUnexpected_matches_the_legacy_espectedError_rule` | `IsUnexpected_matches_the_espectedError_rule` |
| `Login_form_checks_like_the_legacy_yup_schema` | `Login_form_checks_like_the_yup_schema` |
| `Menu_follows_the_roles_in_the_legacy_order` | `Menu_follows_the_roles_in_order` |
| `A_locked_budget_refuses_every_change_with_the_legacy_warnings_until_unlocked` | `A_locked_budget_refuses_every_change_with_the_warnings_until_unlocked` |
| `Adicionar_on_the_last_line_appends_as_legacy` | `Adicionar_on_the_last_line_appends` |
| `Rows_show_the_legacy_columns_icons_and_dates_in_server_order` | `Rows_show_the_columns_icons_and_dates_in_server_order` |
| `A_new_budget_is_checked_like_the_legacy_yup_schema_and_joins_the_top_of_the_list` | `A_new_budget_is_checked_like_the_yup_schema_and_joins_the_top_of_the_list` |
| `Obter_pdf_saves_the_legacy_file_name_and_the_row_shows_the_PDF_as_downloaded` | `Obter_pdf_saves_the_expected_file_name_and_the_row_shows_the_PDF_as_downloaded` |
| `The_copy_path_is_the_legacy_one` | `The_copy_path_is_the_expected_one` |
| `Copy_paths_menus_and_rows_follow_the_legacy_rules` | `Copy_paths_menus_and_rows_follow_the_rules` |
| `Criar_obra_opens_the_legacy_dialog_with_the_total_and_the_due_date_and_checks_it_like_yup` | `Criar_obra_opens_the_dialog_with_the_total_and_the_due_date_and_checks_it_like_yup` |
| `The_job_form_follows_the_legacy_dialog` | `The_job_form_follows_the_dialog_rules` |
| `Entities_are_sorted_ordinally_filtered_like_legacy_and_paged_by_25` | `Entities_are_sorted_ordinally_filtered_and_paged_by_25` |
| `Editing_sends_the_legacy_body_without_the_values_the_entity_lacks_and_updates_the_row` | `Editing_sends_the_body_without_the_values_the_entity_lacks_and_updates_the_row` |
| `A_created_entity_joins_the_whole_list_and_the_success_text_is_the_legacy_one` | `A_created_entity_joins_the_whole_list_and_the_success_text_is_the_expected_one` |
| `The_header_and_the_costs_show_what_the_legacy_page_shows` | `The_header_and_the_costs_show_the_expected_values` |
| `A_state_date_is_saved_when_changed_and_a_failure_is_the_legacy_text` | `A_state_date_is_saved_when_changed_and_a_failure_is_the_expected_text` |
| `An_unknown_job_shows_the_legacy_text` | `An_unknown_job_shows_the_expected_text` |
| `The_board_rules_follow_the_legacy_components` | `The_board_rules_are_the_expected_ones` |
| `The_menu_has_links_with_the_legacy_icons_in_the_legacy_order` | `The_menu_has_links_with_their_icons_in_order` |
| `Every_menu_item_has_its_legacy_icon` | `Every_menu_item_has_its_icon` |
| `The_pie_has_the_legacy_slices_order_and_colors_for_the_local_year` | `The_pie_has_the_expected_slices_order_and_colors_for_the_local_year` |
| `Login_page_shows_the_legacy_form_without_the_remember_checkbox` | `Login_page_shows_the_form_without_the_remember_checkbox` |
| `Adjudicacoes_opens_the_legacy_placeholder_page` | `Adjudicacoes_opens_the_placeholder_page` |
| `An_empty_field_asks_the_empty_number_as_legacy` | `An_empty_field_asks_the_empty_number` |
| `The_field_is_the_legacy_one` | `The_field_is_the_expected_one` |
| `Bytes_is_the_legacy_formatBytes` | `Bytes_is_formatBytes` |
| `The_backup_file_name_is_the_local_time_as_legacy_moment_writes_it` | `The_backup_file_name_is_the_local_time_as_moment_writes_it` |
| `Shows_the_legacy_statistics_cards_and_collection_rows` | `Shows_the_statistics_cards_and_collection_rows` |
| `An_info_failure_shows_the_server_text_or_the_legacy_fallback` | `An_info_failure_shows_the_server_text_or_the_fallback` |
| `A_backup_failure_shows_the_server_text_or_the_legacy_fallback` | `A_backup_failure_shows_the_server_text_or_the_fallback` |
| `A_file_that_is_not_a_backup_is_refused_with_the_legacy_text` | `A_file_that_is_not_a_backup_is_refused_with_the_expected_text` |
| `A_restore_failure_shows_the_server_text_or_the_legacy_fallback` | `A_restore_failure_shows_the_server_text_or_the_fallback` |
| `Upload_progress_is_the_legacy_Math_round_percent` | `Upload_progress_is_the_Math_round_percent` |
| `A_lost_answer_without_this_restore_on_the_server_is_the_legacy_failure` | `A_lost_answer_without_this_restore_on_the_server_is_a_failure` |
| `The_request_has_one_role_slot_per_checkbox_like_the_legacy_dialog` | `The_request_has_one_role_slot_per_checkbox` |
| `Users_are_listed_and_filtered_like_the_legacy_table` | `Users_are_listed_and_filtered` |
| `Editing_a_user_sends_the_legacy_body_and_updates_the_row` | `Editing_a_user_sends_the_expected_body_and_updates_the_row` |
| `Prices_show_in_the_legacy_units_and_are_sent_as_typed` | `Prices_show_in_their_units_and_are_sent_as_typed` |
| `Printers_are_listed_edited_and_saved_with_the_legacy_texts` | `Printers_are_listed_edited_and_saved_with_the_expected_texts` |
| `The_tab_bar_shows_the_legacy_tabs_with_Base_de_Dados_plus_Registos_and_switches_by_click_and_arrow_keys` | `The_tab_bar_shows_the_tabs_with_Base_de_Dados_plus_Registos_and_switches_by_click_and_arrow_keys` |
| `Live_amounts_follow_the_legacy_formulas` | `Live_amounts_follow_the_formulas` |
| `The_margin_color_has_the_legacy_bounds` | `The_margin_color_has_the_expected_bounds` |
| `Each_scenario_prints_what_the_legacy_page_prints` | `Each_scenario_prints_the_expected_text` |
| `A_job_without_statistics_counts_zero_hours_where_the_legacy_page_crashes` | `A_job_without_statistics_counts_zero_hours` |
| `Values_are_the_legacy_strings_in_the_legacy_order` | `Values_are_the_stored_strings_in_order` |
| `A_server_error_shows_the_legacy_notification_and_keeps_the_session` | `A_server_error_shows_the_error_notification_and_keeps_the_session` |
| `Imported_budgets_open_and_save_unchanged_in_the_details_page_like_legacy` | `Imported_budgets_open_and_save_unchanged_in_the_details_page` |
| `Imported_budgets_list_open_edit_revise_and_clone_like_legacy` | `Imported_budgets_list_open_edit_revise_and_clone` |
| `The_board_reads_every_imported_job_in_the_legacy_order_and_changes_nothing` | `The_board_reads_every_imported_job_in_order_and_changes_nothing` |
| `New_hashes_use_the_legacy_format_and_verify` | `New_hashes_use_the_bcryptjs_format_and_verify` |
| `Token_equals_the_legacy_library_output` | `Token_equals_the_expected_output` |
| `Header_json_null_fails_like_the_legacy_TypeError` | `Header_json_null_fails_with_a_TypeError` |
| `Falsy_end_frame_can_be_followed_by_more_frames_like_legacy` | `Falsy_end_frame_can_be_followed_by_more_frames` |
| `Collection_options_and_indexes_become_the_legacy_commands` | `Collection_options_and_indexes_become_the_expected_commands` |
| `Collections_come_in_the_legacy_localeCompare_order_without_views_and_system_collections` | `Collections_come_in_localeCompare_order_without_views_and_system_collections` |
| `Documents_are_the_raw_bytes_in_natural_order_and_the_frames_are_the_legacy_ones` | `Documents_are_the_raw_bytes_in_natural_order_and_the_frames_are_the_dibbak_ones` |
| `Restore_keeps_views_and_system_collections_like_legacy` | `Restore_keeps_views_and_system_collections` |
| `Inserts_of_create_clone_and_new_revision_store_the_legacy_documents` | `Inserts_of_create_clone_and_new_revision_store_the_expected_documents` |
| `The_default_task_and_the_task_copies_are_the_legacy_documents` | `The_default_task_and_the_task_copies_are_the_expected_documents` |
| `Edits_write_what_the_legacy_save_writes_and_answer_the_saved_entity` | `Edits_write_the_expected_changes_and_answer_the_saved_entity` |
| `Edits_write_what_the_legacy_save_writes` | `Edits_write_the_expected_changes` |
| `Search_patterns_match_and_fail_on_mongodb_like_the_legacy_ones` | `Search_patterns_match_and_fail_on_mongodb_as_expected` |
| `Lists_counts_revisions_and_authors_read_like_the_legacy_queries` | `Lists_counts_revisions_and_authors_read_as_expected` |
| `Inserts_store_the_legacy_documents` | `Inserts_store_the_expected_documents` |
| `Renaming_a_missing_folder_fails_as_in_legacy` | `Renaming_a_missing_folder_fails` |
| `A_budget_without_long_texts_looks_exactly_like_the_legacy_PDF` | `A_budget_without_long_texts_looks_exactly_like_the_reference_PDF` |
| `Texts_that_fit_are_drawn_exactly_where_legacy_draws_them` | `Texts_that_fit_are_drawn_exactly_where_the_reference_layout_draws_them` |
| `Pages_of_the_samples_and_the_synthetic_budgets_are_laid_out_as_the_legacy_pdfmake_does` | `Pages_of_the_samples_and_the_synthetic_budgets_are_laid_out_as_the_golden_files` |
| `Pages_of_every_budget_of_the_anonymized_backup_are_laid_out_as_the_legacy_pdfmake_does` | `Pages_of_every_budget_of_the_anonymized_backup_are_laid_out_as_the_golden_digests` |
| `The_assets_are_the_legacy_files` | `The_assets_are_the_expected_files` |
| `The_legacy_layout_looks_like_the_PDF_of_the_legacy_app` | `The_layout_looks_like_the_reference_PDF` |
| `User_edits_write_what_the_legacy_save_writes` | `User_edits_write_the_expected_changes` |
| `Price_updates_write_what_the_legacy_save_writes` | `Price_updates_write_the_expected_changes` |
| `Printer_updates_write_and_answer_what_the_legacy_save_does` | `Printer_updates_write_and_answer_as_expected` |
| `Seeding_writes_the_legacy_initial_documents_once` | `Seeding_writes_the_initial_documents_once` |
| `Login_matches_the_recorded_legacy_step` | `Login_matches_the_recorded_step` |
| `Login_validation_answers_like_the_legacy_code` | `Login_validation_answers_as_the_golden_file_expects` |
| `Missing_or_invalid_token_matches_the_recorded_legacy_step` | `Missing_or_invalid_token_matches_the_recorded_step` |
| `Task_types_are_the_legacy_list_in_any_case` | `Task_types_are_the_expected_list_in_any_case` |
| `Each_legacy_case_gives_the_same_answer_and_documents` | `Each_golden_case_gives_the_expected_answer_and_documents` |
| `Each_legacy_case_gives_the_same_answer_and_label_bytes` | `Each_golden_case_gives_the_expected_answer_and_label_bytes` |
| `Legacy_texts_statuses_and_the_decided_fixes` | `Texts_statuses_and_the_decided_fixes` |
| `Search_reads_the_query_string_like_legacy_express` | `Search_reads_the_query_string_like_express` |
| `The_budget_routes_make_and_move_the_legacy_folders` | `The_budget_routes_make_and_move_the_expected_folders` |
| `What_legacy_fails_on_is_the_D16_text` | `Unusable_data_is_the_D16_text` |
| `The_recorded_legacy_run_replays_with_the_same_answers_and_documents` | `The_recorded_run_replays_with_the_expected_answers_and_documents` |
| `Info_matches_the_recorded_legacy_step_with_this_database` | `Info_matches_the_recorded_step_with_this_database` |
| `Without_the_settings_role_the_legacy_401` | `Without_the_settings_role_a_401` |
| `Backup_matches_the_recorded_legacy_step_and_holds_exactly_the_database` | `Backup_matches_the_recorded_step_and_holds_exactly_the_database` |
| `Indexes_and_collection_options_are_written_as_the_legacy_JSON_and_restore` | `Indexes_and_collection_options_are_written_as_the_dibbak_JSON_and_restore` |
| `A_failure_before_the_first_byte_is_the_legacy_500_text_and_frees_the_lock` | `A_failure_before_the_first_byte_is_the_500_text_and_frees_the_lock` |
| `Response_matches_the_recorded_legacy_step` | `Response_matches_the_recorded_step` |
| `Header_values_missing_from_the_backup_are_left_out_like_legacy` | `Header_values_missing_from_the_backup_are_left_out` |
| `A_rejected_file_is_in_the_status_with_the_legacy_message_and_no_backup_is_made` | `A_rejected_file_is_in_the_status_with_the_expected_message_and_no_backup_is_made` |
| `Path_ids_answer_like_the_legacy_casts` | `Path_ids_answer_as_the_golden_casts` |
| `A_missing_budget_folder_is_the_legacy_500_after_the_job_is_saved_and_no_label_is_printed` | `A_missing_budget_folder_is_a_500_after_the_job_is_saved_and_no_label_is_printed` |
| `Outside_production_the_route_is_the_legacy_400_and_prints_nothing` | `Outside_production_the_route_is_a_400_and_prints_nothing` |
| `An_unhandled_exception_is_the_legacy_500_with_the_request_id_and_the_stack_trace_only_in_the_store` | `An_unhandled_exception_is_a_500_with_the_request_id_and_the_stack_trace_only_in_the_store` |
| `Without_a_prices_document_get_answers_an_empty_object_and_post_fails_like_legacy` | `Without_a_prices_document_get_answers_an_empty_object_and_post_fails` |
