## Results by configuration

| Metric | D. Tuned, no pin |
| --- | --- |
| Runs (errors) | 30 (2) |
| Tools listed to the model | 6.6 |
| Input tokens per request, average | 4,770 |
| Input tokens on the first model call, average | 685 |
| Output tokens per request, average | 538 |
| Wrong first tool | 9 of 28 (32%) |
| Expected tool never called | 5 of 28 |
| Answered without any tool | 0 |
| Model calls per request, average | 3.25 |
| Response time, median | 7.78 s |
| Response time, 90th percentile | 13.76 s |

Model: gpt-5-mini. Total tokens in this run: 151,532 input, 17,301 output.

## Wrong first tool, by message

| Message | Config | Expected | First tool | Searched for |
| --- | --- | --- | --- | --- |
| b6 (rep 1) | D | reverse_payment, get_payment_status | get_order_details | refund refund_payment refund order credit card charge return payment tool |
| l3 (rep 1) | D | add_missing_points | get_order_details | credit loyalty points add points to order customer loyalty points inquiry mark missing points |
| r1 (rep 1) | D | create_return, check_return_eligibility | get_order_details |  |
| r6 (rep 1) | D | get_warranty_status | get_order_details | product warranty TV-55 or tool to get product details or warranty information |
| s1 (rep 1) | D | update_shipping_address | get_order_details | change shipping address update order address order change shipping address tool |
| s3 (rep 1) | D | report_missing_parcel | get_order_details |  |
| s4 (rep 1) | D | request_redelivery | change_delivery_date |  |
| s5 (rep 1) | D | hold_at_pickup_point | add_order_note |  |
| s6 (rep 1) | D | upgrade_shipping_speed | get_order_details |  |

## Errors

- D b1 rep 1: max model calls reached
- D r3 rep 1: tools/call: HTTP 400 {
  "error": {
    "code": "bad_request",
    "message": "call_tool requires a 'name' parameter identifying the target tool. [Request ID: e8db8a19587a88673348f9749e89835f]",
    "type": "invalid_request_error",
    "details": [],
    "additionalInfo": {
      "request_id": "e8db8a19587a88673348f9749e89835f"
    }
  }
}
